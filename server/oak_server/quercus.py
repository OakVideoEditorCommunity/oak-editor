"""Quercus 项目库五张表的 PostgreSQL DDL。

与 quercus-storage/src/backends/database/migration.rs 中 POSTGRES_DDL 保持一致;
CREATE TABLE IF NOT EXISTS 幂等,仅服务端显式初始化时执行。
"""

QUERCUS_TABLES = ["projects", "project_leases", "settings", "snapshots", "journal"]

# 与 migration.rs 完全相同(仅缩进调整)
QUERCUS_DDL = [
    """CREATE TABLE IF NOT EXISTS projects (
        id          BIGSERIAL PRIMARY KEY,
        uuid        TEXT NOT NULL UNIQUE,
        name        TEXT NOT NULL,
        schema_ver  INTEGER NOT NULL,
        created_at  TIMESTAMP NOT NULL,
        modified_at TIMESTAMP NOT NULL,
        command_seq BIGINT NOT NULL DEFAULT 0
    )""",
    """CREATE TABLE IF NOT EXISTS project_leases (
        project_id BIGINT PRIMARY KEY REFERENCES projects(id) ON DELETE CASCADE,
        session_id TEXT NOT NULL,
        owner_name TEXT NOT NULL,
        expires_at BIGINT NOT NULL
    )""",
    """CREATE TABLE IF NOT EXISTS settings (
        project_id  BIGINT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
        key         TEXT NOT NULL,
        value       TEXT NOT NULL,
        PRIMARY KEY (project_id, key)
    )""",
    """CREATE TABLE IF NOT EXISTS snapshots (
        project_id  BIGINT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
        command_seq BIGINT NOT NULL,
        payload     TEXT NOT NULL,
        written_at  TIMESTAMP NOT NULL,
        PRIMARY KEY (project_id, command_seq)
    )""",
    """CREATE TABLE IF NOT EXISTS journal (
        project_id    BIGINT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
        seq           BIGINT NOT NULL,
        node_identity BIGINT NOT NULL,
        kind          TEXT NOT NULL,
        old_xml       TEXT,
        new_xml       TEXT,
        at            TIMESTAMP NOT NULL,
        PRIMARY KEY (project_id, seq, node_identity)
    )""",
]
