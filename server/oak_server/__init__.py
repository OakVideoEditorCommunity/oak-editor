"""Oak 远程项目库 · 网页版服务端。

管理一个共享 PostgreSQL 库:网页端管理用户(每个用户对应一个真实 PG 登录角色),
客户端通过 /api/v1/connect 换取直连连接串。
管理员账号只存在于服务端本地 SQLite,不是 PG 用户。
"""
from datetime import timedelta

from flask import Flask, jsonify, render_template, request

from . import config as config_mod
from . import meta as meta_mod
from . import pgadmin as pg_mod
from .routes_admin import bp as admin_bp
from .routes_api import bp as api_bp
from .routes_setup import bp as setup_bp
from .routes_user import bp as web_bp
from .security import init_csrf


def create_app(cfg=None):
    if cfg is None or isinstance(cfg, dict):
        cfg = config_mod.load(cfg)

    app = Flask(__name__)
    app.config["TESTING"] = cfg.testing
    app.config["MAX_CONTENT_LENGTH"] = 64 * 1024
    app.config["SESSION_COOKIE_HTTPONLY"] = True
    app.config["SESSION_COOKIE_SAMESITE"] = "Lax"
    app.config["PERMANENT_SESSION_LIFETIME"] = timedelta(hours=12)

    meta = meta_mod.Meta(cfg)
    pg = pg_mod.PgAdmin(cfg)
    app.secret_key = meta.get_secret()
    app.extensions["oak_cfg"] = cfg
    app.extensions["oak_meta"] = meta
    app.extensions["oak_pg"] = pg

    init_csrf(app)

    @app.template_filter("ctime")
    def _ctime(ts):
        import datetime

        return datetime.datetime.fromtimestamp(ts).strftime("%Y-%m-%d %H:%M")

    app.register_blueprint(setup_bp)
    app.register_blueprint(admin_bp)
    app.register_blueprint(web_bp)
    app.register_blueprint(api_bp)

    @app.errorhandler(400)
    @app.errorhandler(401)
    @app.errorhandler(403)
    @app.errorhandler(404)
    @app.errorhandler(405)
    @app.errorhandler(429)
    @app.errorhandler(500)
    def _handle_error(e):
        code = getattr(e, "code", 500) or 500
        desc = getattr(e, "description", "服务器内部错误")
        if request.path.startswith("/api/"):
            return jsonify(error=desc), code
        return render_template("error.html", code=code, desc=desc), code

    return app
