"""普通页面:登录/退出、用户自助改密。"""
from flask import (
    Blueprint,
    current_app,
    flash,
    redirect,
    render_template,
    request,
    session,
    url_for,
)

from .pgadmin import PgUnavailable
from .security import (
    login_limiter,
    user_required,
    valid_password,
)

bp = Blueprint("web", __name__)


@bp.get("/")
def index():
    if session.get("admin"):
        return redirect(url_for("admin.home"))
    if session.get("user"):
        return redirect(url_for("web.home"))
    return redirect(url_for("web.login"))


@bp.route("/login", methods=["GET", "POST"])
def login():
    meta = current_app.extensions["oak_meta"]
    pg = current_app.extensions["oak_pg"]
    if request.method == "GET":
        return render_template("login.html")
    username = (request.form.get("username") or "").strip()
    password = request.form.get("password") or ""
    key = f"{request.remote_addr}|{username}"
    if not login_limiter.allow(key):
        abort_msg = "尝试次数过多,请 5 分钟后再试"
        return render_template("login.html", error=abort_msg), 429

    admin = meta.get_admin()
    if admin and username == admin["username"]:
        if meta.verify_admin(username, password):
            session.clear()
            session["admin"] = username
            session.permanent = True
            return redirect(url_for("admin.home"))
    else:
        row = meta.get_role(username)
        if row is not None and not row["disabled"]:
            try:
                ok = pg.check_credentials(username, password)
            except PgUnavailable as e:
                current_app.logger.warning("check_credentials 失败:%s", e)
                return render_template("login.html", error=str(e)), 503
            if ok:
                session.clear()
                session["user"] = username
                session.permanent = True
                return redirect(url_for("web.home"))
    login_limiter.hit(key)
    return render_template("login.html", error="用户名或密码错误"), 401


@bp.get("/logout")
def logout():
    session.clear()
    return redirect(url_for("web.login"))


@bp.get("/home")
@user_required
def home():
    cfg = current_app.extensions["oak_cfg"]
    return render_template(
        "home.html",
        username=session["user"],
        dbname=cfg.pg_database,
        host=cfg.advertised_host,
        port=cfg.advertised_port,
    )


@bp.post("/home/password")
@user_required
def change_password():
    pg = current_app.extensions["oak_pg"]
    username = session["user"]
    old = request.form.get("old_password") or ""
    new = request.form.get("new_password") or ""
    new2 = request.form.get("new_password2") or ""
    try:
        ok = pg.check_credentials(username, old)
    except PgUnavailable:
        flash("数据库暂不可用,请稍后再试")
        return redirect(url_for("web.home"))
    if not ok:
        flash("当前密码不正确")
    elif new != new2:
        flash("两次输入的新密码不一致")
    elif not valid_password(new, username):
        flash("新密码需为 8-64 位,且不能包含用户名")
    else:
        pg.set_password(username, new)
        flash("密码已修改")
    return redirect(url_for("web.home"))
