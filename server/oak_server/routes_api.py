"""客户端接口。

POST /api/v1/connect
  请求:{"username": "...", "password": "..."}
  成功:200 {"connection_string": "postgresql://用户名@host:5432/db?sslmode=prefer"}
        用户名即数据库登录角色名;连接串绝不含密码,客户端复用用户输入的密码直连。
  失败:400 请求格式错误 / 401 用户名或密码错误 / 403 管理员或已禁用
        429 触发限速 / 503 数据库不可达
"""
from flask import Blueprint, current_app, jsonify, request

from .pgadmin import PgUnavailable
from .security import connect_limiter

bp = Blueprint("api", __name__, url_prefix="/api/v1")


@bp.get("/health")
def health():
    pg = current_app.extensions["oak_pg"]
    try:
        pg.ping()
    except Exception:
        return jsonify(status="db_error"), 503
    return jsonify(status="ok")


@bp.post("/connect")
def connect():
    data = request.get_json(silent=True)
    if not isinstance(data, dict):
        return jsonify(error="请求体必须是 application/json"), 400
    username = str(data.get("username") or "")[:128]
    password = str(data.get("password") or "")[:256]
    if not username or not password:
        return jsonify(error="缺少 username 或 password"), 400

    limiter_key = f"{request.remote_addr}|{username}"
    if not connect_limiter.allow(limiter_key):
        return jsonify(error="尝试次数过多,请稍后再试"), 429

    meta = current_app.extensions["oak_meta"]
    pg = current_app.extensions["oak_pg"]

    admin = meta.get_admin()
    if admin and username == admin["username"]:
        return jsonify(error="管理员账号不允许连接项目库"), 403

    row = meta.get_role(username)
    if row is None:
        return jsonify(error="用户名或密码错误"), 401
    if row["disabled"]:
        return jsonify(error="账号已被禁用"), 403

    try:
        ok = pg.check_credentials(username, password)
    except PgUnavailable as e:
        current_app.logger.warning("connect 校验失败:%s", e)
        return jsonify(error=str(e)), 503
    if not ok:
        connect_limiter.hit(limiter_key)
        return jsonify(error="用户名或密码错误"), 401

    return jsonify(connection_string=pg.connection_string(username))
