"""服务端元数据(SQLite 本地文件,目录 0700、文件 0600)。

管理员账号、一次性初始化口令、已创建用户的登记信息只存在这里,
不放进 PostgreSQL —— 任何 PG 登录角色都读不到管理员凭据。
密码只存 Werkzeug 哈希,永不存明文。
"""
import os
import secrets
import sqlite3
import threading
import time

from werkzeug.security import check_password_hash, generate_password_hash

SETUP_TOKEN_TTL = 24 * 3600  # 一次性初始化口令有效期

_SCHEMA = """
CREATE TABLE IF NOT EXISTS admin(
  username TEXT PRIMARY KEY,
  password_hash TEXT NOT NULL,
  created_at REAL NOT NULL
);
CREATE TABLE IF NOT EXISTS roles(
  username TEXT PRIMARY KEY,
  role TEXT NOT NULL,
  disabled INTEGER NOT NULL DEFAULT 0,
  created_at REAL NOT NULL
);
CREATE TABLE IF NOT EXISTS setup_token(
  token TEXT PRIMARY KEY,
  created_at REAL NOT NULL
);
CREATE TABLE IF NOT EXISTS meta(
  key TEXT PRIMARY KEY,
  value TEXT
);
"""


class Meta:
    def __init__(self, cfg):
        os.makedirs(cfg.data_dir, exist_ok=True)
        try:
            os.chmod(cfg.data_dir, 0o700)
        except OSError:
            pass
        self.path = os.path.join(cfg.data_dir, "oak_server.db")
        self._lock = threading.RLock()
        self._conn = sqlite3.connect(self.path, check_same_thread=False)
        self._conn.row_factory = sqlite3.Row
        try:
            os.chmod(self.path, 0o600)
        except OSError:
            pass
        with self._lock, self._conn:
            self._conn.executescript(_SCHEMA)

    # ---- 会话密钥 ----
    def get_secret(self):
        with self._lock:
            row = self._conn.execute("SELECT value FROM meta WHERE key='secret_key'").fetchone()
            if row:
                return row["value"]
            v = secrets.token_hex(32)
            with self._conn:
                self._conn.execute("INSERT INTO meta(key,value) VALUES('secret_key',?)", (v,))
            return v

    # ---- 管理员(唯一) ----
    def admin_exists(self):
        return self._conn.execute("SELECT 1 FROM admin LIMIT 1").fetchone() is not None

    def get_admin(self):
        return self._conn.execute("SELECT * FROM admin ORDER BY created_at LIMIT 1").fetchone()

    def verify_admin(self, username, password):
        row = self._conn.execute(
            "SELECT password_hash FROM admin WHERE username=?", (username,)
        ).fetchone()
        return bool(row) and check_password_hash(row["password_hash"], password)

    def create_admin(self, username, password):
        with self._lock, self._conn:
            if self.admin_exists():
                return False
            self._conn.execute(
                "INSERT INTO admin(username,password_hash,created_at) VALUES(?,?,?)",
                (username, generate_password_hash(password), time.time()),
            )
            return True

    def change_admin_password(self, username, password):
        with self._lock, self._conn:
            self._conn.execute(
                "UPDATE admin SET password_hash=? WHERE username=?",
                (generate_password_hash(password), username),
            )

    # ---- 一次性初始化口令(只在服务器本机控制台输出,防止远程抢注) ----
    def ensure_setup_token(self):
        if self.admin_exists():
            return None
        with self._lock:
            row = self._conn.execute("SELECT token, created_at FROM setup_token").fetchone()
            if row and time.time() - row["created_at"] <= SETUP_TOKEN_TTL:
                return row["token"]
            with self._conn:
                self._conn.execute("DELETE FROM setup_token")
                token = secrets.token_urlsafe(24)
                self._conn.execute(
                    "INSERT INTO setup_token(token,created_at) VALUES(?,?)",
                    (token, time.time()),
                )
            return token

    def token_valid(self, token):
        row = self._conn.execute(
            "SELECT created_at FROM setup_token WHERE token=?", (token,)
        ).fetchone()
        return bool(row) and time.time() - row["created_at"] <= SETUP_TOKEN_TTL

    def consume_token(self, token):
        with self._lock, self._conn:
            cur = self._conn.execute("DELETE FROM setup_token WHERE token=?", (token,))
            return cur.rowcount == 1

    # ---- 已创建的普通用户 ----
    def add_role(self, username, role):
        with self._lock, self._conn:
            self._conn.execute(
                "INSERT INTO roles(username,role,created_at) VALUES(?,?,?)",
                (username, role, time.time()),
            )

    def list_roles(self):
        return self._conn.execute("SELECT * FROM roles ORDER BY created_at").fetchall()

    def get_role(self, username):
        return self._conn.execute(
            "SELECT * FROM roles WHERE username=?", (username,)
        ).fetchone()

    def set_disabled(self, username, flag):
        with self._lock, self._conn:
            self._conn.execute(
                "UPDATE roles SET disabled=? WHERE username=?", (1 if flag else 0, username)
            )
