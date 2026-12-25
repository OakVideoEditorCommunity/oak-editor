"""安全工具:CSRF、登录态装饰器、输入校验、限速。

- CSRF:会话内随机令牌,所有网页表单 POST 必须携带;API(/api/)走 JSON,不适用 Cookie 会话,不参与校验。
- 限速:内存滑动窗口,窗口过期自动恢复,防止在线口令爆破。
"""
import re
import secrets
import threading
import time
from functools import wraps

from flask import abort, current_app, redirect, request, session, url_for

USERNAME_RE = re.compile(r"^[a-z][a-z0-9_]{2,31}$")
# PG 系统保留角色名(pg_ 前缀)+ 本服务内部占用名 + PG 保留账号/管理员名,
# 不允许作为普通用户名,防止撞名已有角色或管理操作改到他人角色
RESERVED_USERNAMES = {
    "postgres", "admin", "oak_users", "users", "owner",
    "template0", "template1", "psql", "pgadmin",
}


def valid_username(u):
    if not USERNAME_RE.fullmatch(u):
        return False
    if u.startswith("pg_"):  # PG 保留前缀
        return False
    return u not in RESERVED_USERNAMES


def valid_password(p, username=""):
    if not (8 <= len(p) <= 64):
        return False
    if username and username.lower() in p.lower():
        return False
    return True


def gen_temp_password():
    return secrets.token_urlsafe(9)


class RateLimiter:
    def __init__(self, max_fails=8, window=300):
        self.max_fails, self.window = max_fails, window
        self._lock = threading.Lock()
        self._hits = {}

    def _get(self, key):
        count, start = self._hits.get(key, (0, time.time()))
        if time.time() - start > self.window:
            return 0, time.time()
        return count, start

    def allow(self, key):
        with self._lock:
            count, _start = self._get(key)
            return count < self.max_fails

    def hit(self, key):
        with self._lock:
            count, start = self._get(key)
            self._hits[key] = (count + 1, start)


login_limiter = RateLimiter(max_fails=8, window=300)
connect_limiter = RateLimiter(max_fails=10, window=300)


def admin_required(f):
    @wraps(f)
    def wrapper(*a, **kw):
        if not session.get("admin"):
            return redirect(url_for("web.login"))
        return f(*a, **kw)

    return wrapper


def user_required(f):
    """登录用户且未被禁用/删除;禁用后会话立即失效。"""

    @wraps(f)
    def wrapper(*a, **kw):
        username = session.get("user")
        if not username:
            return redirect(url_for("web.login"))
        meta = current_app.extensions.get("oak_meta")
        row = meta.get_role(username) if meta else None
        if row is None or row["disabled"]:
            session.clear()
            return redirect(url_for("web.login"))
        return f(*a, **kw)

    return wrapper


def init_csrf(app):
    @app.before_request
    def _ensure_csrf_token():
        if "csrf_token" not in session:
            session["csrf_token"] = secrets.token_hex(16)

    @app.before_request
    def _csrf_protect():
        if request.method != "POST" or request.path.startswith("/api/"):
            return
        expected = session.get("csrf_token") or ""
        sent = request.form.get("csrf_token") or ""
        if not expected or not secrets.compare_digest(expected, sent):
            abort(400, description="CSRF 校验失败,请刷新页面后重试")

    @app.context_processor
    def _csrf_ctx():
        return {"csrf_token": lambda: session.get("csrf_token", "")}
