"""首次初始化:需要一次性口令(只在服务器本机控制台输出,防止远程抢注)。"""
from flask import (
    Blueprint,
    abort,
    current_app,
    flash,
    redirect,
    render_template,
    request,
    session,
    url_for,
)

from .security import valid_password

bp = Blueprint("setup", __name__)


@bp.get("/setup")
def setup_page():
    meta = current_app.extensions["oak_meta"]
    if meta.admin_exists():
        return redirect(url_for("web.index"))
    return render_template("setup.html")


@bp.post("/setup")
def setup_submit():
    meta = current_app.extensions["oak_meta"]
    if meta.admin_exists():
        abort(403, description="系统已完成初始化")

    token = (request.form.get("setup_token") or "").strip()
    pw = request.form.get("password") or ""
    pw2 = request.form.get("password2") or ""

    if not meta.token_valid(token):
        flash("初始化口令无效或已过期,请使用服务器控制台里打印的最新口令")
        return render_template("setup.html", token=token), 400
    if pw != pw2:
        flash("两次输入的密码不一致")
        return render_template("setup.html", token=token), 400
    if not valid_password(pw):
        flash("密码需为 8-64 位")
        return render_template("setup.html", token=token), 400

    if not meta.create_admin("admin", pw):
        abort(403, description="系统已完成初始化")
    meta.consume_token(token)
    session.clear()
    session["admin"] = "admin"
    session.permanent = True
    flash("初始化完成,现在可以创建用户了")
    return redirect(url_for("admin.home"))
