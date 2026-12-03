# WEN Audio Platform 1.1 — 错误码规范

> 版本：1.1.0（新增 -32060）｜ 状态：已冻结
> 实现：`src/WEN.Audio.Contracts/JsonRpcModel.cs` → `ErrorCodes`

## 1. 结构

错误以 JSON-RPC 2.0 error 对象返回：

```json
{ "jsonrpc": "2.0", "id": 7, "error": { "code": -32010, "message": "Asset '...' not found.", "data": {} } }
```

- `code`：整数，取值见下表。
- `message`：人类可读描述（可含 ID）。
- `data`：可选附加信息对象（如 `taskId`、`from`/`to` 状态）。

## 2. 完整清单

### 2.1 JSON-RPC 标准码（协议层）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32700 | PARSE_ERROR | 帧不是合法 JSON / 超过 16MiB 帧上限 |
| -32600 | INVALID_REQUEST | 缺 `method` / `jsonrpc` 非 "2.0" |
| -32601 | METHOD_NOT_FOUND | 方法名不在协议方法表 |
| -32602 | INVALID_PARAMS | 参数无法解析或缺失必填项 |
| -32603 | INTERNAL_ERROR | 未映射的服务端异常 |

### 2.2 安全（-32001..-32004）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32001 | UNAUTHORIZED | 连接未注册即调用业务方法 |
| -32002 | TOKEN_INVALID | 令牌不存在/已被吊销 |
| -32003 | CAPABILITY_DENIED | 方法所需能力超出注册能力集（负向验证见 Security 测试） |
| -32004 | DESTRUCTIVE_OPERATION_NOT_CONFIRMED | 删除等破坏性操作未显式确认参数 |

### 2.3 资产（-32010..-32015）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32010 | ASSET_NOT_FOUND | AssetId 不存在 |
| -32011 | ASSET_LOCATION_MISSING | 指定位置不存在（且资产处于 Available） |
| -32012 | ASSET_STATE_CONFLICT | 操作与资产当前状态矛盾（详见状态机规范） |
| -32013 | CONTENT_HASH_MISMATCH | 提供的哈希与实际内容不符（如 CompleteTask 核对失败） |
| -32014 | ASSET_ALREADY_EXISTS | 同身份重复创建（幂等键冲突的另一路径） |
| -32015 | PENDING_VERIFICATION | 资产处于 PendingVerification，禁止合并/删除等排他操作（宪法 4.1） |

### 2.4 任务（-32020..-32023）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32020 | TASK_NOT_FOUND | TaskId 不存在 |
| -32021 | TASK_STATE_ILLEGAL | 违反任务状态机合法转换（data 带 from/to） |
| -32022 | TASK_NOT_TARGETED_AT_YOU | Accept/Update 非目标任务（targetApp 不匹配） |
| -32023 | TASK_IDEMPOTENCY_CONFLICT | 同幂等键不同参数 |

### 2.4a 任务授权（v1.2，-32024）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32024 | TASK_NOT_AUTHORIZED | 调用方既不是任务发起方也不是执行方（读取或改变该任务） |

### 2.5 操作/应用（-32030..-32032）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32030 | OPERATION_NOT_FOUND | OperationId 不存在 |
| -32031 | APPLICATION_NOT_REGISTERED | 操作引用了未注册应用 |
| -32032 | DUPLICATE_IDEMPOTENCY_KEY | 幂等键已存在且参数不一致 |

### 2.6 版本/迁移/存储（-32040..-32042）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32040 | VERSION_INCOMPATIBLE | 客户端协议版本与 Host 不兼容（主版本不同） |
| -32041 | MIGRATION_IN_PROGRESS | 迁移进行中，写操作暂时拒绝 |
| -32042 | STORAGE_UNAVAILABLE | 数据库不可用（磁盘/锁） |

### 2.7 限流（-32050）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32050 | RATE_LIMITED | 超出单位时间调用配额 |

### 2.8 通用域（v1.1，-32060）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32060 | EVENT_LOOP_DETECTED | 领域事件因果链命中 LoopGuard，拒绝重复自动响应 |

### 2.9 公共文件身份（v1.2，-32070..-32071）

| code | 名称 | 触发条件 |
|------|------|----------|
| -32070 | ASSET_FILE_NOT_FOUND | 指定的 FileId 不存在（或没有当前绑定） |
| -32071 | ASSET_FILE_PATH_CONFLICT | 路径已绑定到另一个资产，拒绝静默改绑 |

### 2.10 本机能力说明书（v1.3，-32080..-32082）

| -32080 | TOOL_NOT_FOUND | 能力说明书中没有该 toolId（需先 DiscoverTools） |
| -32081 | DISCOVERY_FAILED | 扫描整体失败（单个目录失败只进 summary.errors，不报此码） |
| -32082 | TOOL_VERIFICATION_UNSUPPORTED | 该类型暂不支持此验证方式 |

### 2.11 音源库与插件探测（v1.4，-32083..-32085）

| -32083 | LIBRARY_ROOT_NOT_FOUND | 该音源库根目录未登记 |
| -32084 | LIBRARY_ROOT_UNAVAILABLE | 目录不存在或不可访问（添加时校验） |
| -32085 | PLUGIN_PROBE_REJECTED | 上报内容不可接受（如目标不是插件类型） |

## 3. 码段分配规则（ADR-010：冻结）

- `-32700..-32603`：JSON-RPC 标准，禁止挪用。
- `-32001..-32099`：Platform 自定义区间，按域分段：安全 01-04、资产 10-15、任务 20-24、
  操作 30-32、版本迁移 40-42、限流 50、通用域 60、**文件身份 70-71**。
  新错误码在既有段内递增，**不得回收重用**。

## 4. 客户端处理建议

| 类别 | 建议 |
|------|------|
| -32603 / -32042 | 指数退避重试；连续出现上报 |
| -32021 | 本地刷新任务状态后按新状态机推进，不得硬重试同一转换 |
| -32015 | 提示用户"需人工确认"，暂停自动流程 |
| -32022 | 任务非本应用，直接忽略（可能是广播/历史任务） |
| -32032 / -32023 | 用首次返回的结果，不得视为失败重试 |
| -32003 | 停止调用越权方法；检查注册能力清单 |
