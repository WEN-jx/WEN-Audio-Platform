# 开源实现背书：1.2 的六项设计对照

**日期：** 2026-10-29 ｜ **范围：** 只收录对已落地决策有对照价值的公开实现；不做开放式调研。
**配套：** `docs/Architecture/stage1-industry-research.md`（OpenAssetIO / OTIO / UCS 等资产标准），本文补的是**通信、身份、投递、迁移**四块工程实践。

---

## 0. 怎么读这份文档

每节三段：**别人怎么做** → **我们怎么做** → **借鉴了什么、没借鉴什么**。

"借鉴"只指设计取向，不是抄代码。凡是没把握的细节不写进来；写进来的都能追到公开文档或仓库。

---

## 1. 传输与 RPC：StreamJsonRpc

### 别人怎么做

微软的 `microsoft/vs-streamjsonrpc` 在任意 .NET `Stream` / `WebSocket` / `Pipe` 上实现 JSON-RPC 2.0，是 Visual Studio 与 VS Code 语言服务器那条链路的实际底座。除协议本身，它把工程上真正费事的部分做成了库能力：

- 请求取消（取消要能过线，不只是本地取消）
- 把 .NET event 当 notification 推给对端
- 动态客户端代理（客户端可以没有服务端的接口程序集）
- 可插拔的消息格式（JSON 之外可换 MessagePack）
- 传输层与协议层分离：同一套客户端/服务端代码可跑在管道、TCP、WebSocket 上

### 我们怎么做

`ADR-004`：命名管道 + JSON-RPC 2.0，帧 = 单行 JSON，上限 16 MiB；协议层只认字节流，不认管道（`PipeTransport` / `Framing` 与 `ProtocolHandler` 分离）。

- 契约以"接口 + 常量"形式共享：`Methods`、`ErrorCodes`、`JsonRpcModel`
- 事件走 notification（`platform.event`），与请求-响应共用一条连接
- 版本协商独立于传输：`GetPlatformInfo` / `CheckCompatibility`，`Current=1.2`、`MinClient=1.0`
- 客户端为 .NET 首发（`ADR-008`），线格式语言无关

### 借鉴 / 不借鉴

| 借鉴 | 说明 |
|---|---|
| 传输与协议分离 | 换传输不影响协议；测试可用真管道而不必起真实进程 |
| 事件即 notification | 不需要为推送单开一套机制 |
| 显式版本协商 | 先握手再调用，避免"连上了但语义不对" |
| 契约集中在常量 | 方法名/错误码只在一处定义，可被测试枚举校验 |

| 不借鉴 | 原因 |
|---|---|
| 动态代理生成 | 我们的消费方就是 C# 应用，强类型 SDK 更省事、更早暴露错误 |
| MessagePack | 本地管道吞吐不是瓶颈（实测 5000 事件追加 146–343 ms，见 `reports/performance-results.md`），JSON 可读性对排障更值钱 |
| 引入该 NuGet 包 | 我们只需要 JSON-RPC 2.0 的一个子集（无泛型方法重载、无代理、无逐请求取消），自己实现量级很小且能精确控制错误码；引入依赖会带来许可证与版本漂移问题 |

**边界说明：** 自研的代价是"取消语义"只到"关闭连接"这一级，没有 StreamJsonRpc 那种逐请求取消。这在本地 IPC 场景可接受，但已登记为已知差异（`docs/Spec/implementation-status.md`）。

---

## 2. 身份 vs 路径：MediaStore 与 beets

这是 1.2 最核心的一项改动（`FileId` / `asset_file_map`，`ADR-012`），两个公开实现给了同一条结论：**路径是位置，不是身份**。

### 别人怎么做

**Android MediaStore**

- 每条媒体记录有稳定的 `_id`，对外暴露的是 `content://media/.../<_id>` 这样的 URI，**用 `_id` 构造句柄**，而不是拼路径。
- `_data`（绝对路径）自 Android 10（分区存储）起对第三方应用不再可靠：即使能查出字符串，FUSE 层也会拒绝直接文件访问；对非本应用创建的文件还可能返回 null。
- 官方推荐的姿态是：只传 `_id` / URI，I/O 一律走 `ContentResolver`。

**beets（音乐库管理器）**

- `items` 表有 `id INTEGER PRIMARY KEY`，路径单独存一列（且是 BLOB，为了让非 UTF-8 路径也能无损往返）。
- 移动/重命名曲目时由 `beet move` **改 path、保 id**，标签、播放统计等挂在 id 上的数据不动。
- 社区里最典型的事故是：库里存的是**硬编码绝对路径**，整库换盘后只能靠手写 `UPDATE items SET path = replace(path, '/old/', '/new/')` 补救——官方 FAQ 列的三条选项里两条都带"会丢数据"。

两条合起来：**用稳定 id 指认对象、把路径降级为"当前位置"这一属性**，是媒体库类系统的共识做法；把路径当主键，搬家就是灾难。

### 我们怎么做

- `AssetId`（UUIDv7）与 `FileId`（UUIDv7）都是**路径无关**的身份；路径只出现在 `asset_file_map.path` 这一列。
- 一次绑定 = 一条 `(fileId, assetId, locationId, path, state)`；同一路径同时只能有一条 `Active`（部分唯一索引 `WHERE state = 0`），移动后旧行转 `Superseded` 保留历史。
- `MoveAssetFile` 与 `BindAssetFile` 分离：**移动保 FileId**，重复绑定同一路径是幂等 no-op，抢别人已占的路径报 `ASSET_FILE_PATH_CONFLICT(-32071)`。
- 文件丢了标 `Missing`，**身份不丢**（对应 MediaStore "URI 还在、内容可能暂时取不到"）。

### 借鉴 / 不借鉴

| 借鉴 | 说明 |
|---|---|
| 稳定 id 指认、路径降级为属性 | 与 MediaStore `_id`、beets `id` 同构 |
| 移动/重命名要显式 API | beets 的 `beet move` 就是"改 path 保 id"，我们对应 `MoveAssetFile` |
| 历史行不删只转状态 | 便于回答"这个文件以前在哪"，beets 靠插件记，我们放进主表 |
| 内容哈希与身份分离 | 与 `ADR-006` 一致：`ContentId` 是内容指纹，`AssetId` 是对象身份，两者不互为前提 |

| 不借鉴 | 原因 |
|---|---|
| `ContentId` 作为主键 | 内容一改身份就断，派生/转码场景会变成"每次导出都是新对象" |
| 路径存 BLOB | .NET 侧字符串到 SQLite 的往返本身无损；BLOB 是 Python 生态的历史包袱 |
| 让应用各自维护"路径→对象"映射 | 这正是本次要消灭的重复建设：Cleaner 与 Library 各存一份，必然漂移 |

**事实校验点：** `_data` 废弃与 `_id` 用法见 Android 官方 `MediaStore` 文档与分区存储迁移说明；beets 的 `items.id` / `path` 列与"换盘需改 path"见其 `library.py` 与 FAQ。

---

## 3. 事件投递：事务性外发（transactional outbox）

### 别人怎么做

微服务里成熟做法叫 **transactional outbox**：把"业务状态变更"和"待发事件"写在**同一个本地事务**里（outbox 表），提交后由独立的中继去投递；投递失败重试，重试仍有上限；语义是**至少一次**，重复由消费方按幂等键吸收。绝不承诺"恰好一次"，因为那需要跨系统的两阶段提交。

### 我们怎么做

- `events` 表既是事实源也是 outbox：`PlatformDatabase.WriteAsync` 把状态变更与事件追加放在同一事务（单写入者闸门）。
- 在线投递：`EventDispatcher` 有限重试（3 次、50 ms 起 2 倍退避、上限 500 ms），成功后清除失败记录，仍失败则落 `event_delivery_failures` 一行（可 `GetDeliveryFailures` 查）。
- 离线补偿：消费方按游标 `SubscribeEvents` 补拉断线期间事件，再逐条 `AcknowledgeEvent`。
- 幂等：`IdempotencyKey` 由生产方给出，消费方负责不重复执行破坏性动作；平台只做"同一键不重复入库"。

### 借鉴 / 不借鉴

| 借鉴 | 说明 |
|---|---|
| 状态+事件同事务 | 避免"库改了、事件没发"或反之 |
| 有界重试 + 失败可见 | 不做无限重试，失败必须留痕而不是静默丢弃 |
| 至少一次 + 消费方幂等 | 语义诚实，不吹"恰好一次" |

| 不借鉴 | 原因 |
|---|---|
| 独立 outbox 表 + 外置中继 | 本地单机、单写入者，`events` 表本身就能承担 outbox 职责，多一张表只是多一处不一致 |
| 跨进程消息队列 | 引入运维面，收益不明显 |
| 平台侧去重投递 | 去重需要理解业务语义，平台做不到也不该假装做到 |

**已知取舍：** 重复投递是允许的。消费方必须幂等——这条已写进 `event-protocol.md` 与 `ADR-007`，不是隐含约定。

---

## 4. 迁移与备份

### 别人怎么做

数据库迁移工具的通行惯例（Flyway / Liquibase / EF Core 一类）：迁移是**单向、有序、有版本号**的；破坏性变更前先备份；迁移失败要么整批回滚，要么停在明确的中间态并明确告知；版本记录表是判断"当前处于哪一版"的唯一依据。

### 我们怎么做（`ADR-010` / `ADR-013`）

- `schema_migrations` 记已应用版本，`CurrentSchemaVersion` 是代码侧唯一常量。
- 有待应用迁移且库非空时，先用 SQLite `BackupDatabase` 建备份 → `PRAGMA integrity_check` → 校验 `schema_migrations` 行数一致，**通过才动库**。
- 迁移失败抛 `MigrationFailedException` 并带备份路径；原库不变。
- 备份清理只删本策略产生的 `platform-pre-v*.db`，保留 3 份——不碰用户自己的备份。

### 借鉴 / 不借鉴

| 借鉴 | 说明 |
|---|---|
| 版本表为唯一事实 | 不靠"猜表结构"判断版本 |
| 迁移前备份且验证可用 | 只备份不验证等于没备份 |
| 失败即停、不半途而废 | 宁可拒绝启动，也不带着半迁移的库继续跑 |

| 不借鉴 | 原因 |
|---|---|
| 引入 Flyway/EF Migrations | 我们只有 3 个版本、纯手写 SQL，引入框架反而多一层抽象与额外依赖 |
| 每次启动都备份 | 全新库与无待应用迁移时备份是纯浪费 |

---

## 5. 任务交接与鉴权

### 别人怎么做

跨进程/跨服务交接任务（作业队列、编排系统）的通行约束：

- 任务有**明确参与方**（发起方、执行方），第三方不可推进他人任务的状态；
- 状态机单向，终态不可回退；
- 执行方幂等：同一 `IdempotencyKey` 重复上报结果返回既有结果而不是报错；
- 读取也受权限约束——能看到任务内容本身就是一种权限。

### 我们怎么做（`ADR-014`）

- `EnsureTarget`（只有执行方能推进/判失败）、`EnsureParticipant`（只有参与方能取消/读取）、越权抛 `TASK_NOT_AUTHORIZED(-32024)`。
- 发起方想放弃走 `CancelTask`，不走 `FailTask`——语义分开，避免"任何应用都能把别人的任务改成失败"。
- `CompleteTask` / `FailTask` 重复调用幂等；`TaskStateMachine` 只允许合法迁移。

### 借鉴 / 不借鉴

| 借鉴 | 说明 |
|---|---|
| 参与方模型 | 与作业队列的 owner/worker 约束同构 |
| 终态幂等 | 客户端重试不该制造错误 |
| 读也鉴权 | 防任务内容跨应用泄露 |

| 不借鉴 | 原因 |
|---|---|
| 引入完整 RBAC / 令牌作用域体系 | 当前只有"应用身份 + 能力声明"两级，够用；更细的权限等真实需求出现再说 |

---

## 6. 我们刻意不做的（防过度工程清单）

| 不做 | 理由 |
|---|---|
| gRPC / protobuf | 本地 IPC、单一语言生态，收益不抵代码生成与版本管理成本 |
| 消息中间件 | 单机单写入者，SQLite WAL + events 表已足够 |
| 分布式事务 / 两阶段提交 | 没有跨机器事务需求；"至少一次 + 幂等"更简单也更诚实 |
| 通用 ORM | 表少、SQL 明确，ORM 只会隐藏索引与事务边界 |
| 自建"通用文件表" | 应用已有自己的文件概念；平台只加 `asset_file_map` 这一层关联，不动应用表结构 |
| 动态代理 / 反射式 RPC 客户端 | 强类型 SDK 编译期就能发现契约漂移 |

---

## 7. 对三个应用的意义

- **Cleaner**：只需在清理/搬运动作后调用 `MoveAssetFile`，不必自己维护"旧路径→新路径"的映射表。
- **Library**：53.8 万条现有数据不动；需要与平台对齐时，用 `GetAssetFileByPath` 认领已有资产，再逐条 `BindAssetFile`。
- **Audio Bus**：与文件身份无关，保持音频引擎职责不变。

这三条与 `docs/Spec/implementation-status.md` 的能力分级一致：**平台提供身份与事件，业务语义留在应用**。

---

## 8. 参考来源

| 主题 | 来源 |
|---|---|
| JSON-RPC over pipe | `microsoft/vs-streamjsonrpc`（README 与官方文档站 microsoft.github.io/vs-streamjsonrpc） |
| 媒体身份 vs 路径 | Android `MediaStore` 官方文档；分区存储（Scoped Storage）迁移说明 |
| 库表身份与移动 | beets `beets/library.py`（`items.id` / `path`）、beets FAQ「更换库目录」 |
| 事务性外发 | transactional outbox 模式（微服务模式目录） |
| 迁移惯例 | Flyway / Liquibase / EF Core Migrations 的版本表与备份约定 |

> 本文只做设计背书。真正生效的约束在 ADR 与 `docs/Spec/*`；如两者冲突，以 ADR 与代码为准，并把冲突记进 `implementation-status.md`。
