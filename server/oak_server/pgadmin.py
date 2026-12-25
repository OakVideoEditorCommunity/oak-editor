"""PostgreSQL 管理操作。

只通过服务端配置的管理员连接执行;标识符一律用 psycopg.sql.Identifier 转义,
值一律参数化,用户输入不可能进入 SQL 文本。密码只经参数传递,不会写入日志。

用户名即登录角色名(不加前缀);组角色 oak_users 是独立专用 NOLOGIN 名,
统一持有五张表和序列的读写权限。建表/迁移只允许由 init 命令完成。
"""
from urllib.parse import quote

import psycopg
from psycopg import sql

from .quercus import QUERCUS_DDL, QUERCUS_TABLES

GROUP_ROLE = "oak_users"  # 组角色:独立专用 NOLOGIN 名,普通用户经 IN ROLE 继承其权限

# 校验口令时必须要求服务端做口令认证,杜绝 pg_hba trust/peer 等免密方式
# 让任意密码通过。需 libpq >= 16;旧版本尽力而为(README 要求 scram)。
def _libpq_supports_require_auth():
    try:
        from psycopg import pq

        return pq.version() >= 160000
    except Exception:
        return False


class PgError(Exception):
    pass


class PgUnavailable(PgError):
    """数据库不可达或不可用,区别于口令错误。"""


class PgAdmin:
    def __init__(self, cfg):
        self.cfg = cfg
        self.group_role = GROUP_ROLE

    # ---- 连接 ----
    def _admin_kwargs(self):
        kw = dict(
            host=self.cfg.pg_host,
            port=self.cfg.pg_port,
            user=self.cfg.pg_admin_user,
            connect_timeout=5,
            autocommit=True,
        )
        if self.cfg.pg_admin_password:
            kw["password"] = self.cfg.pg_admin_password
        return kw

    def connect(self, dbname=None):
        return psycopg.connect(dbname=dbname or self.cfg.pg_database, **self._admin_kwargs())

    @staticmethod
    def _role_exists(cur, name):
        cur.execute("SELECT 1 FROM pg_roles WHERE rolname=%s", (name,))
        return cur.fetchone() is not None

    def ping(self):
        """连通性检查(健康检查用)。"""
        conn = self.connect()
        try:
            conn.execute("SELECT 1")
        finally:
            conn.close()

    # ---- 共享库与 Quercus 表(仅 init 命令调用,服务启动不自动执行) ----
    def ensure_database(self):
        try:
            conn = self.connect(dbname="postgres")
        except psycopg.OperationalError:
            conn = self.connect(dbname="template1")
        try:
            cur = conn.cursor()
            cur.execute("SELECT 1 FROM pg_database WHERE datname=%s", (self.cfg.pg_database,))
            if cur.fetchone() is None:
                cur.execute(sql.SQL("CREATE DATABASE {}").format(sql.Identifier(self.cfg.pg_database)))
        finally:
            conn.close()

    def ensure_quercus_schema(self):
        """初始化:建组角色 + 五张表(幂等),并精确授权。

        普通角色从此只能读写这五张表和对应序列,不能建表/迁移
        (public schema 的 CREATE 对 PUBLIC 和组角色都收回)。
        只动本服务的对象,不改默认权限、不给无关对象授权。
        """
        conn = self.connect()
        try:
            cur = conn.cursor()
            group = sql.Identifier(self.group_role)
            conn.autocommit = False
            cur.execute("SET LOCAL search_path TO public")
            cur.execute("SELECT rolcanlogin OR rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls OR EXISTS (SELECT 1 FROM pg_auth_members WHERE member=pg_roles.oid) FROM pg_roles WHERE rolname=%s", (self.group_role,))
            existing = cur.fetchone()
            if existing and existing[0]:
                raise PgError("oak_users 已存在且具有其他权限，请管理员检查角色配置")
            if not existing:
                cur.execute(sql.SQL("CREATE ROLE {} NOLOGIN").format(group))
            for ddl in QUERCUS_DDL:
                cur.execute(ddl)

            # 收回历史/默认授权,再按最小范围精确授予
            cur.execute("REVOKE CREATE ON SCHEMA public FROM PUBLIC")
            cur.execute(sql.SQL("REVOKE CREATE ON SCHEMA public FROM {}").format(group))
            cur.execute(sql.SQL("GRANT USAGE ON SCHEMA public TO {}").format(group))
            for t in QUERCUS_TABLES:
                cur.execute(
                    sql.SQL("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE {} TO {}").format(
                        sql.Identifier(t), group
                    )
                )
            for seq in self._serial_sequences(cur):
                cur.execute(
                    sql.SQL("GRANT USAGE ON SEQUENCE {} TO {}").format(
                        sql.Identifier(seq), group
                    )
                )
            conn.commit()
        finally:
            conn.close()

    @staticmethod
    def _serial_sequences(cur):
        cur.execute(
            "SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
            "WHERE c.oid = pg_get_serial_sequence('public.projects','id')::regclass"
        )
        return [r[0] for r in cur.fetchall()]

    def check_schema(self):
        """只检查不修改:返回问题列表,空列表表示就绪。服务启动时提示用。"""
        problems = []
        try:
            conn = self.connect()
        except psycopg.Error as e:
            return [f"无法连接 PostgreSQL:{e}"]
        try:
            cur = conn.cursor()
            conn.autocommit = False
            cur.execute("SET LOCAL search_path TO public")
            cur.execute("SELECT rolcanlogin OR rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls OR EXISTS (SELECT 1 FROM pg_auth_members WHERE member=pg_roles.oid) FROM pg_roles WHERE rolname=%s", (self.group_role,))
            existing = cur.fetchone()
            if existing and existing[0]:
                raise PgError("oak_users 已存在且具有其他权限，请管理员检查角色配置")
            if not existing:
                problems.append(f"缺少组角色 {self.group_role}")
            for t in QUERCUS_TABLES:
                cur.execute("SELECT to_regclass(%s)", ("public." + t,))
                if cur.fetchone()[0] is None:
                    problems.append(f"缺少表 {t}")
        finally:
            conn.close()
        return problems

    # ---- 受管角色(用户名即角色名;只能管理本服务在 SQLite 登记过的用户,由路由层保证) ----
    def role_name(self, username):
        return username

    def create_role(self, username, password):
        role = self.role_name(username)
        conn = self.connect()
        try:
            cur = conn.cursor()
            if self._role_exists(cur, role):
                raise PgError(f"角色 {role} 已存在")
            cur.execute(
                sql.SQL("CREATE ROLE {} LOGIN PASSWORD {} IN ROLE {}").format(
                    sql.Identifier(role), sql.Literal(password), sql.Identifier(self.group_role)
                )
            )
            return role
        finally:
            conn.close()

    def set_password(self, username, password):
        conn = self.connect()
        try:
            conn.execute(
                sql.SQL("ALTER ROLE {} WITH PASSWORD {}").format(
                    sql.Identifier(self.role_name(username)), sql.Literal(password)
                )
            )
        finally:
            conn.close()

    def terminate_sessions(self, username):
        conn = self.connect()
        try:
            conn.execute(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity "
                "WHERE usename=%s AND pid <> pg_backend_pid()",
                (self.role_name(username),),
            )
        finally:
            conn.close()

    def set_login(self, username, enabled):
        if not enabled:
            self.terminate_sessions(username)  # 禁用即踢掉现有会话
        conn = self.connect()
        try:
            kw = "LOGIN" if enabled else "NOLOGIN"
            conn.execute(
                sql.SQL("ALTER ROLE {} WITH " + kw).format(sql.Identifier(self.role_name(username)))
            )
        finally:
            conn.close()

    def role_can_login(self, role):
        conn = self.connect()
        try:
            row = conn.execute("SELECT rolcanlogin FROM pg_roles WHERE rolname=%s", (role,)).fetchone()
            return bool(row and row[0])
        finally:
            conn.close()

    def check_credentials(self, username, password):
        """用用户自己的角色真实连接一次 PG 来验证口令。

        require_auth 强制服务端必须做口令认证:pg_hba 配成 trust/peer 等
        免密方式时连接会被 libpq 拒绝,绝不可能接受任意密码。
        返回 True/False;数据库不可达抛 PgUnavailable(调用方转 503)。
        """
        kw = dict(
            host=self.cfg.pg_host,
            port=self.cfg.pg_port,
            dbname=self.cfg.pg_database,
            user=self.role_name(username),
            password=password,
            connect_timeout=5,
        )
        if _libpq_supports_require_auth():
            kw["require_auth"] = "scram-sha-256,md5,password"
        try:
            conn = psycopg.connect(**kw)
            conn.close()
            return True
        except psycopg.OperationalError as e:
            msg = str(e)
            # 连接阶段的认证失败在 psycopg3 里是裸 OperationalError,
            # 按 libpq 消息区分「口令错误」「免密配置」与「数据库不可达」。
            # 细节只留在服务端日志,不给用户透传原始消息(脱敏)。
            if "password authentication failed" in msg:
                return False
            if "authentication method requirement" in msg or "require_auth" in msg:
                raise PgUnavailable(
                    "PostgreSQL 未启用口令认证(pg_hba 为 trust/peer 等免密方式),无法安全校验密码;"
                    "请把 pg_hba.conf 中该库的认证方法改为 scram-sha-256 后重试"
                ) from None
            raise PgUnavailable("数据库暂不可用,请稍后再试") from None
        except psycopg.Error:
            return False

    def connection_string(self, username):
        """客户端直连连接串,绝不含密码;密码由客户端复用用户输入。用户名即登录名。"""
        host = self.cfg.advertised_host
        if ":" in host and not host.startswith("["):
            host = f"[{host}]"
        s = "postgresql://{}@{}:{}/{}".format(
            self.role_name(username),
            host,
            self.cfg.advertised_port,
            quote(self.cfg.pg_database, safe=""),
        )
        if self.cfg.sslmode:
            s += "?sslmode=" + self.cfg.sslmode
        return s
