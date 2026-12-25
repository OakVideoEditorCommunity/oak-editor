"""端到端测试:网页流程 + /api/v1/connect + 真实 PG 读写与权限。"""
import re
import time

import psycopg
import pytest

from conftest import admin_create_user, get_csrf, login, setup_admin
from oak_server.pgadmin import PgAdmin


# ---------- 初始化与安全 ----------

def test_setup_requires_local_token(client, app):
    """没有本机口令无法完成首次初始化(防远程抢注),口令不出现在页面里。"""
    assert not app.extensions["oak_meta"].admin_exists()
    page = client.get("/setup").get_data(as_text=True)
    token = app.extensions["oak_meta"].ensure_setup_token()
    assert token not in page  # 口令只在本机控制台输出

    rv = client.post("/setup", data={
        "csrf_token": get_csrf(client, "/setup"), "setup_token": "guessed-token",
        "password": "whatever-123", "password2": "whatever-123",
    })
    assert rv.status_code == 400
    assert not app.extensions["oak_meta"].admin_exists()


def test_setup_and_replay_blocked(client, app):
    pw = setup_admin(client, app)
    assert app.extensions["oak_meta"].admin_exists()
    # 初始化完成后 /setup 不再可用
    assert client.get("/setup").status_code == 302
    assert client.post("/setup", data={
        "csrf_token": get_csrf(client, "/login"), "setup_token": "",
        "password": pw, "password2": pw,
    }).status_code == 403


def test_admin_login_and_csrf_enforced(client, app):
    pw = setup_admin(client, app)
    # 缺少 CSRF 令牌的表单 POST 被拒绝
    rv = client.post("/login", data={"username": "admin", "password": pw})
    assert rv.status_code == 400
    rv = login(client, "admin", pw)
    assert rv.status_code == 302
    assert client.get("/admin/").status_code == 200


def test_passwords_not_stored_plaintext(app, client):
    pw = setup_admin(client, app)
    raw = open(app.extensions["oak_meta"].path, "rb").read()
    assert pw.encode() not in raw


# ---------- 用户管理 ----------

def _mkuser(client, name, password="user-pass-123"):
    rv = admin_create_user(client, name, password)
    assert rv.status_code == 302


def test_admin_create_user_real_pg_role(client, app):
    setup_admin(client, app)
    _mkuser(client, "alice")
    meta = app.extensions["oak_meta"]
    row = meta.get_role("alice")
    assert row and row["role"] == "alice"  # 用户名即数据库登录角色名,不加前缀
    assert app.extensions["oak_pg"].role_can_login("alice")


@pytest.mark.parametrize("bad", ["x';drop table projects;--", "users", "OWNER", "-abc", "ab"])
def test_invalid_usernames_rejected(client, app, bad):
    setup_admin(client, app)
    admin_create_user(client, bad)
    assert app.extensions["oak_meta"].get_role(bad) is None


@pytest.mark.parametrize("reserved", ["postgres", "admin", "oak_users", "pg_monitor", "template1"])
def test_reserved_usernames_rejected(client, app, reserved):
    """PG 保留账号、管理员名、组角色名、pg_ 前缀一律拒绝。"""
    setup_admin(client, app)
    admin_create_user(client, reserved)
    assert app.extensions["oak_meta"].get_role(reserved) is None


def test_existing_role_name_rejected(client, app):
    """拒绝创建与已有 PG 角色同名的用户(不能管理/覆盖他人角色)。"""
    setup_admin(client, app)
    cfg = app.extensions["oak_cfg"]
    admin_conn = psycopg.connect(host=cfg.pg_host, port=cfg.pg_port, dbname="postgres",
                                 user=cfg.pg_admin_user, password=cfg.pg_admin_password,
                                 autocommit=True)
    admin_conn.execute("CREATE ROLE mallory NOLOGIN")
    admin_conn.close()
    rv = admin_create_user(client, "mallory")
    assert rv.status_code == 302
    assert app.extensions["oak_meta"].get_role("mallory") is None
    page = client.get("/admin/").get_data(as_text=True)
    assert "已存在" in page


# ---------- 临时密码:只渲染一次、no-store、不进 flash/session ----------

def test_temp_password_rendered_once_no_store(client, app):
    setup_admin(client, app)
    # 不填密码 → 自动生成临时密码,一次性页面展示
    csrf = get_csrf(client, "/admin/")
    rv = client.post("/admin/users/create", data={"csrf_token": csrf, "name": "tina"})
    assert rv.status_code == 200
    assert rv.headers.get("Cache-Control") == "no-store"
    page = rv.get_data(as_text=True)
    m = re.search(r'<code class="secret">([^<]+)</code>', page)
    assert m
    temp_pw = m.group(1)
    assert len(temp_pw) >= 8

    # 密码不进 flash:后续管理页看不到
    later = client.get("/admin/").get_data(as_text=True)
    assert temp_pw not in later
    # 旧页面刷新(重放 POST)会创建同名用户失败,不会再次展示同一密码页面
    rv2 = client.post("/admin/users/create", data={"csrf_token": csrf, "name": "tina"})
    assert temp_pw not in rv2.get_data(as_text=True)
    # 临时密码可直接登录
    assert client.post("/api/v1/connect",
                       json={"username": "tina", "password": temp_pw}).status_code == 200


def test_admin_resets_password_old_login_dead(client, app):
    setup_admin(client, app)
    _mkuser(client, "fred", "user-secret-4")
    csrf = get_csrf(client, "/admin/")
    rv = client.post("/admin/users/fred/reset", data={"csrf_token": csrf})
    assert rv.status_code == 200
    assert rv.headers.get("Cache-Control") == "no-store"
    # 旧密码立即失效
    assert client.post("/api/v1/connect",
                       json={"username": "fred", "password": "user-secret-4"}).status_code == 401
    m = re.search(r'<code class="secret">([^<]+)</code>', rv.get_data(as_text=True))
    assert m
    new_pw = m.group(1)
    # 新密码只显示这一次;管理页不再包含
    assert new_pw not in client.get("/admin/").get_data(as_text=True)
    assert client.post("/api/v1/connect",
                       json={"username": "fred", "password": new_pw}).status_code == 200


# ---------- /api/v1/connect ----------

def test_connect_api_success_and_real_rw(client, app):
    setup_admin(client, app)
    _mkuser(client, "bob", "user-secret-1")
    rv = client.post("/api/v1/connect", json={"username": "bob", "password": "user-secret-1"})
    assert rv.status_code == 200
    conn_str = rv.get_json()["connection_string"]
    assert conn_str.startswith("postgresql://bob@")  # 用户名即登录名
    assert "user-secret-1" not in conn_str  # 连接串绝不含密码
    assert re.search(r":\d+/oak_test_", conn_str)
    assert "sslmode=prefer" in conn_str

    # 客户端用连接串 + 自己的密码真实直连:五张表与序列可读写
    conn = psycopg.connect(conn_str, password="user-secret-1", connect_timeout=5)
    conn.autocommit = True
    conn.execute(
        "INSERT INTO projects(uuid,name,schema_ver,created_at,modified_at) "
        "VALUES('u-1','p1',1,now(),now()) RETURNING id"
    )
    pid = conn.execute("SELECT id FROM projects WHERE uuid='u-1'").fetchone()[0]
    conn.execute("INSERT INTO settings(project_id,key,value) VALUES(%s,'k','v')", (pid,))
    conn.execute("INSERT INTO snapshots(project_id,command_seq,payload,written_at) "
                 "VALUES(%s,1,'{}',now())", (pid,))
    conn.execute("INSERT INTO journal(project_id,seq,node_identity,kind,at) "
                 "VALUES(%s,1,1,'add',now())", (pid,))
    conn.execute("INSERT INTO project_leases(project_id,session_id,owner_name,expires_at) "
                 "VALUES(%s,'s','bob',0)", (pid,))
    seq = conn.execute("SELECT nextval('projects_id_seq')").fetchone()[0]
    assert isinstance(seq, int)
    conn.close()


def test_connect_api_failures(client, app):
    setup_admin(client, app)
    _mkuser(client, "carol", "user-secret-9")
    # 错误密码 → 401
    assert client.post("/api/v1/connect",
                       json={"username": "carol", "password": "wrong-pass"}).status_code == 401
    # 未知用户 → 401
    assert client.post("/api/v1/connect",
                       json={"username": "nobody", "password": "x"}).status_code == 401
    # 管理员不允许连接 → 403
    assert client.post("/api/v1/connect",
                       json={"username": "admin", "password": "admin-pass-123"}).status_code == 403
    # 非法请求体 → 400
    assert client.post("/api/v1/connect", data="not-json",
                       content_type="application/json").status_code == 400


def test_check_credentials_requires_password_auth(client, app, monkeypatch):
    """libpq >= 16 时必须带 require_auth:trust 等免密方式下绝不接受任意密码。"""
    from psycopg import pq

    if pq.version() < 160000:
        pytest.skip("libpq < 16 无 require_auth")
    setup_admin(client, app)
    _mkuser(client, "nate", "user-secret-7")
    pg = app.extensions["oak_pg"]

    captured = {}
    real_connect = psycopg.connect

    def spy(**kw):
        captured.update(kw)
        return real_connect(**kw)

    monkeypatch.setattr("oak_server.pgadmin.psycopg.connect", spy)
    assert pg.check_credentials("nate", "user-secret-7") is True
    assert "trust" not in captured["require_auth"]
    assert "scram-sha-256" in captured["require_auth"]
    assert pg.check_credentials("nate", "any-password") is False  # 任意密码不被接受


# ---------- 两用户共享读写 ----------

def test_two_users_share_read_write(client, app):
    setup_admin(client, app)
    _mkuser(client, "alice2", "user-secret-a")
    _mkuser(client, "bob2", "user-secret-b")

    def conn_as(user, pw):
        s = client.post("/api/v1/connect",
                        json={"username": user, "password": pw}).get_json()["connection_string"]
        c = psycopg.connect(s, password=pw, connect_timeout=5)
        c.autocommit = True
        return c

    ca = conn_as("alice2", "user-secret-a")
    ca.execute("INSERT INTO projects(uuid,name,schema_ver,created_at,modified_at) "
               "VALUES('shared-1','共享项目',1,now(),now())")
    ca.close()

    cb = conn_as("bob2", "user-secret-b")
    row = cb.execute("SELECT name FROM projects WHERE uuid='shared-1'").fetchone()
    assert row and row[0] == "共享项目"  # bob 能读到 alice 的行
    cb.execute("UPDATE projects SET name='改名' WHERE uuid='shared-1'")
    cb.execute("INSERT INTO journal(project_id,seq,node_identity,kind,at) "
               "SELECT id,1,2,'edit',now() FROM projects WHERE uuid='shared-1'")
    cb.close()

    ca = conn_as("alice2", "user-secret-a")
    assert ca.execute("SELECT name FROM projects WHERE uuid='shared-1'").fetchone()[0] == "改名"
    ca.close()


# ---------- 禁用 / 限速恢复 ----------

def test_disabled_user_kicked_and_blocked(client, app):
    setup_admin(client, app)
    _mkuser(client, "dave", "user-secret-2")
    assert login(client, "dave", "user-secret-2").status_code == 302
    assert client.get("/home").status_code == 200

    cfg = app.extensions["oak_cfg"]
    conn_str = client.post("/api/v1/connect",
                           json={"username": "dave", "password": "user-secret-2"}
                           ).get_json()["connection_string"]
    session = psycopg.connect(conn_str, password="user-secret-2", connect_timeout=5)
    session.autocommit = True

    # 切回管理员会话执行禁用
    client.get("/logout")
    login(client, "admin", "admin-pass-123")
    csrf = get_csrf(client, "/admin/")
    rv = client.post("/admin/users/dave/toggle", data={"csrf_token": csrf})
    assert rv.status_code == 302

    # 现有数据库会话被踢掉
    with pytest.raises(psycopg.Error):
        session.execute("SELECT 1")
    # 已有网页会话立即失效
    assert client.get("/home").status_code == 302
    # connect API 与网页登录都被拒
    assert client.post("/api/v1/connect",
                       json={"username": "dave", "password": "user-secret-2"}).status_code == 403
    assert login(client, "dave", "user-secret-2").status_code in (401, 403, 429)
    session.close()

    # 重新启用后恢复
    client.post("/admin/users/dave/toggle", data={"csrf_token": csrf})
    assert client.post("/api/v1/connect",
                       json={"username": "dave", "password": "user-secret-2"}).status_code == 200
    assert login(client, "dave", "user-secret-2").status_code == 302


def test_login_rate_limit_recovers(client, app, monkeypatch):
    """限速窗口过期后自动恢复。"""
    from oak_server import security

    setup_admin(client, app)
    _mkuser(client, "ivan", "user-secret-8")
    monkeypatch.setattr(security.login_limiter, "max_fails", 2)
    monkeypatch.setattr(security.login_limiter, "window", 0.05)
    assert login(client, "ivan", "wrong-1").status_code == 401
    assert login(client, "ivan", "wrong-2").status_code == 401
    assert login(client, "ivan", "user-secret-8").status_code == 429  # 限流中
    time.sleep(0.06)  # 窗口过期
    assert login(client, "ivan", "user-secret-8").status_code == 302  # 恢复


def test_user_changes_own_password(client, app):
    setup_admin(client, app)
    _mkuser(client, "erin", "user-secret-3")
    assert login(client, "erin", "user-secret-3").status_code == 302
    csrf = get_csrf(client, "/home")
    rv = client.post("/home/password", data={
        "csrf_token": csrf, "old_password": "user-secret-3",
        "new_password": "new-secret-33", "new_password2": "new-secret-33",
    })
    assert rv.status_code == 302
    assert client.post("/api/v1/connect",
                       json={"username": "erin", "password": "user-secret-3"}).status_code == 401
    assert client.post("/api/v1/connect",
                       json={"username": "erin", "password": "new-secret-33"}).status_code == 200


# ---------- PG 侧权限:不能建表/迁移 ----------

def test_regular_user_cannot_create_table(client, app):
    """所有建表/迁移只能由 init 完成;普通角色 CREATE TABLE 必失败。"""
    setup_admin(client, app)
    _mkuser(client, "gina", "user-secret-5")
    conn_str = client.post("/api/v1/connect",
                           json={"username": "gina", "password": "user-secret-5"}
                           ).get_json()["connection_string"]
    conn = psycopg.connect(conn_str, password="user-secret-5", connect_timeout=5)
    conn.autocommit = True
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("CREATE TABLE hack(id int)")
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("CREATE TABLE public.another(id int)")
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("ALTER TABLE projects ADD COLUMN evil int")
    conn.close()


def test_no_privilege_escalation(client, app):
    setup_admin(client, app)
    _mkuser(client, "henry", "user-secret-6")
    conn_str = client.post("/api/v1/connect",
                           json={"username": "henry", "password": "user-secret-6"}
                           ).get_json()["connection_string"]
    conn = psycopg.connect(conn_str, password="user-secret-6", connect_timeout=5)
    conn.autocommit = True
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("CREATE EXTENSION pg_trgm")
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("ALTER ROLE postgres WITH PASSWORD 'hacked'")
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("CREATE ROLE intruder LOGIN")
    # 不能删掉别人的表
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        conn.execute("DROP TABLE projects")
    conn.close()


def test_schema_init_idempotent_and_minimal(client, app):
    """重复初始化不报错,且不产生多余授权。"""
    setup_admin(client, app)
    cfg = app.extensions["oak_cfg"]
    pg = PgAdmin(cfg)
    pg.ensure_quercus_schema()  # 再跑一遍(幂等)
    problems = pg.check_schema()
    assert problems == []

    conn = pg.connect()
    try:
        rows = conn.execute(
            "SELECT grantee, privilege_type FROM information_schema.role_table_grants "
            "WHERE table_schema='public' AND table_name='projects' "
            "AND grantee IN ('oak_users','PUBLIC')"
        ).fetchall()
        privs = {r[1] for r in rows if r[0] == "oak_users"}
        assert privs == {"SELECT", "INSERT", "UPDATE", "DELETE"}
        assert all(r[0] != "PUBLIC" for r in rows)  # PUBLIC 无任何表权限
    finally:
        conn.close()


def test_admin_credentials_invisible_to_pg_users(client, app):
    """管理员不存在于 PG:角色列表里没有,也无法用其登录。"""
    setup_admin(client, app)
    pg = app.extensions["oak_pg"]
    assert not pg.role_can_login("admin")
    cfg = app.extensions["oak_cfg"]
    with pytest.raises(psycopg.OperationalError):
        psycopg.connect(host=cfg.pg_host, port=cfg.pg_port, dbname=cfg.pg_database,
                        user="admin", password="admin-pass-123", connect_timeout=5)
