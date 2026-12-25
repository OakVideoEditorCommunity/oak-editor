"""配置:默认读 <数据目录>/config.json(初始化向导生成),环境变量优先。"""
import json
import os
from dataclasses import asdict, dataclass


@dataclass
class Config:
    data_dir: str = "./data"        # 服务端数据目录(SQLite、config.json)
    pg_host: str = "127.0.0.1"      # PostgreSQL 地址(服务端管理连接)
    pg_port: int = 5432
    pg_admin_user: str = "postgres"  # PG 管理账号(需 CREATEROLE,通常用超级用户)
    pg_admin_password: str = ""
    pg_database: str = "oak_projects"  # 共享库名
    public_host: str = ""           # 连接串里通告给客户端的地址,默认同 pg_host
    public_port: int = 0            # 同上,默认同 pg_port
    sslmode: str = "prefer"         # 连接串附加参数;内网无 TLS 用 prefer 即可
    listen_host: str = "127.0.0.1"
    listen_port: int = 8632
    testing: bool = False

    @property
    def advertised_host(self):
        return self.public_host or self.pg_host

    @property
    def advertised_port(self):
        return self.public_port or self.pg_port

    def save(self):
        os.makedirs(self.data_dir, mode=0o700, exist_ok=True)
        path = os.path.join(self.data_dir, "config.json")
        with os.fdopen(os.open(path, os.O_CREAT | os.O_TRUNC | os.O_WRONLY, 0o600), "w", encoding="utf-8") as f:
            json.dump(asdict(self), f, ensure_ascii=False, indent=2)
        os.chmod(path, 0o600)


_ENV_MAP = {
    "OAK_DATA_DIR": "data_dir", "OAK_PG_HOST": "pg_host", "OAK_PG_PORT": "pg_port",
    "OAK_PG_ADMIN_USER": "pg_admin_user", "OAK_PG_ADMIN_PASSWORD": "pg_admin_password",
    "OAK_PG_DATABASE": "pg_database", "OAK_PUBLIC_HOST": "public_host",
    "OAK_PUBLIC_PORT": "public_port", "OAK_SSLMODE": "sslmode",
    "OAK_LISTEN_HOST": "listen_host",
    "OAK_LISTEN_PORT": "listen_port",
}

_INT_FIELDS = {"pg_port", "public_port", "listen_port"}


def load(env=None):
    env = os.environ if env is None else env
    cfg = Config(data_dir=(env.get("OAK_DATA_DIR", "./data").strip() or "./data"))

    path = os.path.join(cfg.data_dir, "config.json")
    if os.path.exists(path):
        with open(path, encoding="utf-8") as f:
            for k, v in json.load(f).items():
                if hasattr(cfg, k) and k != "data_dir":
                    setattr(cfg, k, v)

    for env_key, field in _ENV_MAP.items():
        v = env.get(env_key)
        if v is None or v == "":
            continue
        setattr(cfg, field, int(v) if field in _INT_FIELDS else v)
    return cfg
