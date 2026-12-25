"""管理员界面:创建用户、重置密码、启用/禁用。

临时密码只渲染一次(no-store 页面),绝不进 flash/session/URL/日志;
渲染过的页面里不再出现该密码。
"""
from flask import (
    Blueprint,
    abort,
    current_app,
    flash,
    make_response,
    redirect,
    render_template,
    request,
    session,
    url_for,
)

from .pgadmin import PgError
from .security import admin_required, gen_temp_password, valid_password, valid_username

bp = Blueprint("admin", __name__, url_prefix="/admin")


def _back():
    return redirect(url_for("admin.home"))


def _render_once(template, **ctx):
    """临时密码一次性页面:no-store,绝不缓存。"""
    resp = make_response(render_template(template, **ctx))
    resp.headers["Cache-Control"] = "no-store"
    return resp


@bp.get("/")
@admin_required
def home():
    meta = current_app.extensions["oak_meta"]
    pg = current_app.extensions["oak_pg"]
    users = []
    for r in meta.list_roles():
        d = dict(r)
        d["can_login"] = pg.role_can_login(r["role"])
        users.append(d)
    return render_template("admin.html", users=users)


@bp.post("/users/create")
@admin_required
def create_user():
    meta = current_app.extensions["oak_meta"]
    pg = current_app.extensions["oak_pg"]
    username = (request.form.get("name") or "").strip()
    password = request.form.get("password") or ""
    auto = not password
    if auto:
        password = gen_temp_password()
    if not valid_username(username):
        flash("用户名需为 3-32 位,以小写字母开头,只能含小写字母/数字/下划线,"
              "且不能是 postgres/admin 等保留名或 pg_ 开头")
        return _back()
    if not valid_password(password, username):
        flash("密码需为 8-64 位,且不能包含用户名")
        return _back()
    if meta.get_role(username):
        flash("用户名已存在")
        return _back()
    try:
        role = pg.create_role(username, password)
    except PgError as e:
        flash(f"创建失败:{e}")
        return _back()
    meta.add_role(username, role)
    if auto:
        return _render_once("secret_once.html", heading="用户已创建",
                            username=username, password=password,
                            hint="这是初始密码,只显示这一次,请立即转达用户并提醒尽快修改。")
    flash(f"用户 {username} 已创建")
    return _back()


@bp.post("/users/<username>/reset")
@admin_required
def reset_password(username):
    meta = current_app.extensions["oak_meta"]
    pg = current_app.extensions["oak_pg"]
    if meta.get_role(username) is None:
        abort(404)
    password = gen_temp_password()
    pg.set_password(username, password)
    return _render_once("secret_once.html", heading="密码已重置",
                        username=username, password=password,
                        hint="新密码只显示这一次,旧密码已立即失效,请立即转达用户。")


@bp.post("/users/<username>/toggle")
@admin_required
def toggle_user(username):
    meta = current_app.extensions["oak_meta"]
    pg = current_app.extensions["oak_pg"]
    row = meta.get_role(username)
    if row is None:
        abort(404)
    disable = not row["disabled"]
    pg.set_login(username, enabled=not disable)
    meta.set_disabled(username, disable)
    flash(f"已禁用 {username},其数据库会话已被断开,网页登录也已失效" if disable else f"已启用 {username}")
    return _back()


@bp.route("/password", methods=["GET", "POST"])
@admin_required
def change_password():
    meta = current_app.extensions["oak_meta"]
    if request.method == "GET":
        return render_template("admin_password.html")
    old = request.form.get("old_password") or ""
    new = request.form.get("new_password") or ""
    new2 = request.form.get("new_password2") or ""
    admin_name = session.get("admin")
    if not meta.verify_admin(admin_name, old):
        flash("当前密码不正确")
    elif new != new2:
        flash("两次输入的新密码不一致")
    elif not valid_password(new, admin_name):
        flash("新密码需为 8-64 位,且不能包含用户名")
    else:
        meta.change_admin_password(admin_name, new)
        flash("管理员密码已修改")
        return _back()
    return render_template("admin_password.html")
