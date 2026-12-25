"""测试基座:起一个独立临时 PG 实例(每个测试用例一个临时数据库 + 临时数据目录,
不碰用户数据)。PG 路径解析顺序:OAK_PGTEST_BIN / OAK_PGTEST_LIB 环境变量,
否则从 PATH 找 initdb/pg_ctl;都没有则跳过 PG 相关测试。
"""
import os
import re
import shutil
import socket
import subprocess
import sys
import uuid
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))


def _find_pg_bin():
    env = os.environ.get("OAK_PGTEST_BIN")
    if env:
        return env
    initdb = shutil.which("initdb")
    return str(Path(initdb).parent) if initdb else ""


PG_BIN = _find_pg_bin()
PG_LIB = os.environ.get("OAK_PGTEST_LIB", "")


def pg_env():
    e = os.environ.copy()
    if PG_LIB:
        e["LD_LIBRARY_PATH"] = PG_LIB + os.pathsep + e.get("LD_LIBRARY_PATH", "")
    return e


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p


@pytest.fixture(scope="session")
def pgserver(tmp_path_factory):
    if not PG_BIN or not (Path(PG_BIN) / "initdb").exists():
        pytest.skip("未找到 PostgreSQL:请安装或设置 OAK_PGTEST_BIN(及 OAK_PGTEST_LIB)")
    base = tmp_path_factory.mktemp("pg")
    data, sock = base / "data", base / "sock"
    sock.mkdir()
    port = free_port()
    pwfile = base / "pw"
    pwfile.write_text("postgres-test-pw")
    subprocess.run(
        [f"{PG_BIN}/initdb", "-D", str(data), "-U", "postgres", "-A", "scram-sha-256",
         f"--pwfile={pwfile}", "--no-sync"],
        check=True, env=pg_env(), capture_output=True,
    )
    subprocess.run(
        [f"{PG_BIN}/pg_ctl", "-D", str(data), "-o", f"-p {port} -k {sock}",
         "-w", "-l", str(base / "log"), "start"],
        check=True, env=pg_env(), capture_output=True,
    )
    yield {"host": "127.0.0.1", "port": port, "user": "postgres", "password": "postgres-test-pw"}
    subprocess.run([f"{PG_BIN}/pg_ctl", "-D", str(data), "-m", "fast", "stop"],
                   env=pg_env(), capture_output=True)


@pytest.fixture()
def app(pgserver, tmp_path):
    import psycopg
    from psycopg import sql as pgsql

    from oak_server import create_app
    from oak_server.config import Config
    from oak_server.pgadmin import PgAdmin

    dbname = "oak_test_" + uuid.uuid4().hex[:12]

    def admin_conn():
        return psycopg.connect(host=pgserver["host"], port=pgserver["port"],
                               dbname="postgres", user=pgserver["user"],
                               password=pgserver["password"], autocommit=True)

    admin = admin_conn()
    admin.execute(pgsql.SQL("CREATE DATABASE {}").format(pgsql.Identifier(dbname)))
    admin.close()

    cfg = Config(data_dir=str(tmp_path / "data"), pg_host=pgserver["host"],
                 pg_port=pgserver["port"], pg_admin_user=pgserver["user"],
                 pg_admin_password=pgserver["password"], pg_database=dbname,
                 sslmode="prefer", testing=True)
    PgAdmin(cfg).ensure_quercus_schema()
    application = create_app(cfg)
    yield application

    admin = admin_conn()
    try:
        admin.execute(pgsql.SQL("DROP DATABASE {} WITH (FORCE)").format(pgsql.Identifier(dbname)))
    except psycopg.Error:
        admin.execute(pgsql.SQL("DROP DATABASE {}").format(pgsql.Identifier(dbname)))
    admin.close()


@pytest.fixture()
def client(app):
    return app.test_client()


def get_csrf(client, path):
    html = client.get(path).get_data(as_text=True)
    m = re.search(r'name="csrf_token" value="([^"]+)"', html)
    assert m, f"页面缺少 csrf 字段:{path}"
    return m.group(1)


def setup_admin(client, app, password="admin-pass-123"):
    """完成首次初始化,返回管理员密码。"""
    token = app.extensions["oak_meta"].ensure_setup_token()
    csrf = get_csrf(client, "/setup")
    rv = client.post("/setup", data={
        "csrf_token": csrf, "setup_token": token,
        "password": password, "password2": password,
    })
    assert rv.status_code == 302
    return password


def login(client, username, password):
    csrf = get_csrf(client, "/login")
    return client.post("/login", data={
        "csrf_token": csrf, "username": username, "password": password,
    })


def admin_create_user(client, username, password="user-pass-123"):
    csrf = get_csrf(client, "/admin/")
    return client.post("/admin/users/create", data={
        "csrf_token": csrf, "name": username, "password": password,
    })
