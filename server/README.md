# Oak 远程项目库 · 网页版服务端

用网页界面管理一个**共享 PostgreSQL 项目库**:管理员创建/重置/禁用用户,
每个用户对应一个真实 PG 登录角色(**用户名就是登录名,不加前缀**),
Oak(Quercus)客户端凭连接串直连数据库,共同读写同一份五张项目表。

- 管理员账号只存在于服务端本地 SQLite,**不是 PG 用户**,PG 普通用户读不到管理凭据
- **建表/迁移只能由初始化命令完成**;普通用户只能读写五张表和对应序列,不能建表、不能提权
- 客户端接口 `POST /api/v1/connect`,返回的连接串**绝不含密码**

## 1. 安装

```bash
cd server
python3 -m venv .venv
.venv/bin/pip install -r requirements.txt
```

需要 Python 3.10+ 和一个可用的 PostgreSQL 15+(客户端直连 PG,不经过本服务转发流量)。

## 2. 初始化(只做一次)

建议使用独立的项目数据库。初始化会收回 public 模式对 PUBLIC 的建表权限。
请为这个服务保留专用的 PostgreSQL 组角色 `oak_users`。同一集群内的角色跨库共享。

无论在 Oak 中通过管理服务登录，还是手工输入 PostgreSQL 连接串，客户端都只检查表结构。
缺表或结构不兼容时，Oak 会中止本次连接，提示联系管理员。初始化命令能创建缺失的表，
不会改写已有表的列和约束。升级旧库前请备份，由管理员核对版本并单独处理结构变更。

```bash
.venv/bin/python run.py init
```

向导会问几个问题(PG 地址、共享库名、PG 管理员账号密码、客户端看到的地址端口),
然后**创建共享库、五张项目表和权限**,最后打印一次性初始化口令:

```
初始化完成!接下来:
  1. 启动服务:  python run.py run
  2. 在服务器本机浏览器打开:  http://127.0.0.1:8632/setup
  3. 输入下面的一次性初始化口令,按页面提示设置管理员密码:
       xxxxxxxx(只显示这一次,24 小时内有效)
```

启动服务(`python run.py run`)只是检查数据库是否已初始化,**不会自动建表或迁移**;
缺表时只会打印提示,请重新运行 `init`。

### 2.1 重要:PG 必须启用电口令认证(安全配置)

用户密码的校验依赖 PostgreSQL 自身的口令认证。请确认 `pg_hba.conf` 中
对本库的记录是 **`scram-sha-256`**(至少 `md5`):

```
# TYPE  DATABASE        USER            ADDRESS                 METHOD
host    oak_projects    all             192.168.0.0/16          scram-sha-256
host    oak_projects    all             127.0.0.1/32            scram-sha-256
```

如果配成 `trust`(免密),**任何人都能用任意密码通过校验**,服务端无法阻止
(服务端已用 libpq `require_auth` 强制拒绝免密,但正确做法是直接在 PG 侧配好)。
改完 `pg_hba.conf` 执行 `SELECT pg_reload_conf();` 或重启 PG 生效。
密码加密方式用 scram:`SET password_encryption = 'scram-sha-256';`(PG 14+ 默认已是)。

## 3. 日常使用

```bash
.venv/bin/python run.py run          # 默认监听 127.0.0.1:8632
.venv/bin/python run.py run --host 0.0.0.0 --port 80   # 局域网访问时
```

- 管理员登录 `/login`(用户名 `admin`):创建用户、重置密码、禁用(立即踢掉数据库
  会话和网页登录)/启用、修改管理员密码。
- 创建用户时不填密码会自动生成**临时密码**,只在页面上显示一次
  (该页面禁止缓存);请立即转达用户并提醒尽快修改。
- 普通用户登录后可**修改自己的 PG 密码**。

## 4. 客户端对接约定

```
POST <服务地址>/api/v1/connect
Content-Type: application/json

{"username": "...", "password": "..."}
```

- 成功 `200`:`{"connection_string": "postgresql://用户名@主机:端口/库名?sslmode=prefer"}`
  连接串**不含密码**;客户端用用户输入的密码直连 PG(复用原密码)。
- 失败:`400` 请求格式错误 / `401` 用户名或密码错误 / `403` 管理员账号或已禁用 /
  `429` 触发限速(稍后自动恢复)/ `503` 数据库不可达或未启用电口令认证。
- 管理员账号不允许连接。`sslmode` 由服务端配置(见下),内网无 TLS 用
  `prefer` 即可,需要证书校验可配 `verify-full`。

curl 示例:

```bash
curl -s -X POST http://127.0.0.1:8632/api/v1/connect \
  -H 'Content-Type: application/json' \
  -d '{"username":"alice","password":"她的密码"}'
```

### 4.1 手动直连(不用客户端时)

任何支持 PostgreSQL 的工具都能直接连,用户名/密码与服务端网页登录相同:

```bash
psql "postgresql://alice@192.168.1.10:5432/oak_projects"   # 然后输入 alice 的密码
# 或
psql -h 192.168.1.10 -p 5432 -U alice -d oak_projects
```

注意连接的是 **PostgreSQL 端口(默认 5432)**,不是本服务的 8632。
客户端机器需要能直连 5432,防火墙/安全组要放行;本服务(8632)只用于网页管理
和换取连接串。

## 5. 配置

向导会把配置写到 `<数据目录>/config.json`(权限 0600,含 PG 管理密码);
环境变量优先级更高:

| 环境变量 | 说明 | 默认 |
|---|---|---|
| `OAK_DATA_DIR` | 服务端数据目录 | `./data` |
| `OAK_PG_HOST` / `OAK_PG_PORT` | PG 地址/端口(服务端管理连接) | `127.0.0.1` / `5432` |
| `OAK_PG_ADMIN_USER` / `OAK_PG_ADMIN_PASSWORD` | PG 管理账号(需能建角色/建库) | `postgres` / 空 |
| `OAK_PG_DATABASE` | 共享库名 | `oak_projects` |
| `OAK_PUBLIC_HOST` / `OAK_PUBLIC_PORT` | 客户端连接串里通告的地址端口 | 同 PG 地址端口 |
| `OAK_SSLMODE` | 连接串附加参数 | `prefer` |
| `OAK_LISTEN_HOST` / `OAK_LISTEN_PORT` | 网页服务监听 | `127.0.0.1` / `8632` |

## 6. 安全设计

- 管理员凭据存本地 SQLite(目录 0700、文件 0600),密码只存 Werkzeug 哈希;
  PG 普通用户根本读不到。
- 首次初始化必须持有本机控制台打印的一次性口令(24 小时有效,用后作废),
  口令不进 URL/日志。
- 临时密码只渲染一次(`Cache-Control: no-store`),不进 flash/会话/URL/日志。
- 用户名白名单:小写字母开头,仅小写字母/数字/下划线;拒绝 `postgres`、`admin`、
  `oak_users`、`pg_` 前缀等保留名,拒绝与已有 PG 角色重名——**管理操作只会动本服务
  登记过的用户角色,碰不到他人角色**。
- 所有 SQL 标识符用 `psycopg.sql.Identifier` 转义、值全部参数化或 `Literal` 安全引用,
  用户输入无法进入 SQL 文本。
- 网页表单全部校验 CSRF 令牌;登录与 connect 接口有内存限速(窗口过期自动恢复)。
- 口令校验用 `require_auth` 强制 PG 做口令认证:pg_hba 配成 trust/peer 等免密方式时
  直接拒绝,不会接受任意密码(正确配置见 2.1)。
- 普通角色只继承组角色 `oak_users`(NOLOGIN)的权限:public schema 的 USAGE、
  五张表的读写和项目 ID 序列的 USAGE。**CREATE 已收回,不能建表/迁移**,无管理权限。
- 禁用 = `NOLOGIN` + 踢掉现有数据库会话 + 网页会话立即失效;重置密码后旧密码立即失效。
- 密码和连接错误细节不出现在任何响应中(异常已脱敏,细节只进服务端日志)。

## 7. 运行测试

测试会**独立拉起一个临时 PG 实例**,每个用例一个临时数据库,不碰任何真实数据:

```bash
cd server
.venv/bin/python -m pytest tests -q
```

PG 查找顺序:环境变量 `OAK_PGTEST_BIN`(可执行目录)、`OAK_PGTEST_LIB`(可选,
附加库目录),否则用 `PATH` 里的 `initdb`;都找不到则跳过 PG 测试。

## 8. 已知限制

- 适合内网/小团队场景:网页服务是 Flask 开发服务器,生产建议放在反向代理之后
  并开启 HTTPS(网页登录有 Cookie 会话);PG 侧按需配置 TLS(`sslmode`)。
- 限速器是进程内存实现,多进程部署时不共享。
