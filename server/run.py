#!/usr/bin/env python3
"""Oak 远程项目库 · 网页版服务端

用法:
  python run.py init   # 初始化向导:连接 PG、建共享库与五张表、生成一次性初始化口令
  python run.py run    # 启动服务(默认 127.0.0.1:8632)
"""
import argparse
import getpass
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from oak_server import create_app  # noqa: E402
from oak_server.config import Config, load  # noqa: E402
from oak_server.meta import Meta  # noqa: E402
from oak_server.pgadmin import PgAdmin  # noqa: E402


def cmd_init(_args):
    print("=== Oak 远程项目库 · 初始化向导 ===")
    print("将在 PostgreSQL 中创建共享库与 Quercus 五张项目表。\n")
    host = input("PostgreSQL 地址 [127.0.0.1]: ").strip() or "127.0.0.1"
    port = input("PostgreSQL 端口 [5432]: ").strip() or "5432"
    db = input("共享数据库名 [oak_projects]: ").strip() or "oak_projects"
    admin = input("PG 管理员用户名(需能创建角色,通常为 postgres) [postgres]: ").strip() or "postgres"
    pwd = getpass.getpass("PG 管理员密码(免密登录直接回车): ")
    pub = input("客户端连接地址(供连接串使用,默认同上): ").strip() or host
    pubport = input("客户端连接端口 [同 PG 端口]: ").strip() or port
    sslmode = input("客户端 sslmode(内网无 TLS 用 prefer)[prefer]: ").strip() or "prefer"
    data = input("服务端数据目录 [./data]: ").strip() or "./data"

    cfg = Config(
        data_dir=data, pg_host=host, pg_port=int(port), pg_admin_user=admin,
        pg_admin_password=pwd, pg_database=db, public_host=pub,
        public_port=int(pubport), sslmode=sslmode,
    )
    print("\n正在初始化,请稍候……")
    try:
        pg = PgAdmin(cfg)
        pg.ensure_database()
        pg.ensure_quercus_schema()
    except Exception as e:
        print(f"连接 PostgreSQL 失败:{e}")
        sys.exit(1)
    cfg.save()
    token = Meta(cfg).ensure_setup_token()
    print("\n初始化完成!接下来:")
    print("  1. 启动服务:  python run.py run")
    print("  2. 在服务器本机浏览器打开:  http://127.0.0.1:8632/setup")
    print("  3. 输入下面的一次性初始化口令,按页面提示设置管理员密码:")
    print(f"       {token}")
    print("     (口令只在上面显示这一次,24 小时内有效,请妥善保存,不要发给他人)")
    print()
    print("  重要:普通用户密码校验依赖 PG 的口令认证。")
    print("       请确认 pg_hba.conf 对该库使用 scram-sha-256(至少 md5),")
    print("       若配成 trust(免密),任何人都能以任意密码通过校验!")
    print("       客户端建表已被禁止,建表/迁移只能由本 init 命令完成。")


def cmd_run(args):
    cfg = load(dict(os.environ, OAK_DATA_DIR=args.data) if args.data else None)
    cfg.listen_host = args.host or cfg.listen_host
    cfg.listen_port = args.port or cfg.listen_port
    app = create_app(cfg)
    meta = app.extensions["oak_meta"]
    problems = app.extensions["oak_pg"].check_schema()
    if problems:
        print("警告:数据库尚未完成初始化,服务不会自动建表/迁移:")
        for p in problems:
            print(f"  - {p}")
        print("请运行:  python run.py init")
    if not meta.admin_exists():
        token = meta.ensure_setup_token()
        print("尚未初始化管理员。请在服务器本机浏览器打开:  "
              f"http://127.0.0.1:{cfg.listen_port}/setup")
        print(f"然后输入一次性初始化口令:  {token}")
    app.run(host=cfg.listen_host, port=cfg.listen_port, threaded=True)


def main():
    p = argparse.ArgumentParser(description="Oak 远程项目库服务端")
    sub = p.add_subparsers(dest="cmd", required=True)
    pi = sub.add_parser("init", help="初始化向导")
    pi.set_defaults(func=cmd_init)
    pr = sub.add_parser("run", help="启动服务")
    pr.add_argument("--host", default=None)
    pr.add_argument("--port", type=int, default=0)
    pr.add_argument("--data", default="")
    pr.set_defaults(func=cmd_run)
    args = p.parse_args()
    if args.cmd == "run" and not args.host:
        args.host = os.environ.get("OAK_LISTEN_HOST", "")
    args.func(args)


if __name__ == "__main__":
    main()
