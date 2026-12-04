# 交接文档索引与当前基线

> 最后核对：2026-12-04 ｜ Platform `0b7c08f`（发行 2.0.0，协议 1.4）
>
> **本文件是基线。** 下面四份专项文档写于各自接入时点，其中若干事实已经变了。
> 每份文档顶部都有「现状对照」，先看那一节再看正文，否则会照着过期的表结构施工。

---

## 1. 当前基线（以代码为准）

| 项 | 值 | 出处 |
|---|---|---|
| 发行版本 | Platform 2.0.0 ｜ Cleaner 2.0.0 ｜ Library 2.0.0 ｜ Audio Bus 4.0.0 | git tag |
| 协议版本 | `Current = "1.4"`，`MinClient = "1.0"`，`Contract = "1.4"` | `Contracts/UniversalModel.cs` |
| Host 版本 | `"2.0.0"`（`GetPlatformInfo` 的 `hostVersion`） | 同上 |
| 方法数 | **47 个 Host 方法 + 1 个通知** | `Contracts/JsonRpcModel.cs` |
| 传输 | 命名管道 `WEN.Audio.Platform.v1` + JSON-RPC 2.0，单行帧上限 16 MiB | `JsonRpcModel.cs` |
| 数据库 | SQLite WAL，21 张表，Schema v5，迁移前强制备份 | `Storage/` |

**产品版本 ≠ 协议版本。** 2026-12-03 四个产品统一发了大版本（Platform/Cleaner/Library 2.0.0、
Audio Bus 4.0.0），但协议仍是 1.4、最低客户端仍是 1.0——1.x 客户端照常握手。

## 2. 授权模型（两套并存，按「或」合并）

- **枚举能力** `Capability`（Scan/Hash/Move/Rename/Organize/Search/Resolve/AssetManagement/…）
- **字符串声明** `CapabilityDeclaration`，命名空间 `platform.capability.*`：
  `read`（读说明书）、`verify`（上报插件探测结果）、`discover`（发起发现）

两者是「或」的关系：任一套满足即可通过。**没有登记在任何一套表里的方法，对已注册会话放行**
（`Security.cs` 的 `Authorize`）。生态三方法就是按这条规则的。

## 3. 接入方最常用的 8 个方法

| 场景 | 方法 | 备注 |
|---|---|---|
| 握手 | `RegisterApplication` → `CheckCompatibility` → `GetApplicationCapabilities` | 三步，缺一不可 |
| 建资产 | `CreateAsset` | 返回 `AssetId`，一次生成永不改写 |
| 登记文件身份 | `BindAssetFile` | 幂等；同一资产+路径重复调用返回同一身份 |
| 搬家 | `MoveAssetFile` | FileId 不变，换 LocationId，保留历史位置 |
| 标记缺失 | `SetAssetFileState` | 1.4 起才真正接入协议；区分 `Missing` / `OfflineVolume` |
| 按路径反查 | `GetAssetFileByPath` | 用于"我扫描到的文件是不是别人已登记的" |
| 上报插件探测 | `ReportPluginProbe` | 需声明 `platform.capability.verify` |
| 读生态 | `GetEcosystemSnapshot` / `ListProducts` / `GetProductManifest` | 只读，注册即可 |

## 4. 三个容易踩的事实

1. **Platform 不会发 `AssetHashUpdated`**，因为它连"给已有资产写回哈希"的 API 都没有。
   内容哈希请从 `AssetVersionCreated` 的信封 `contentId` 或 `Version.ContentSnapshot.Hash` 取。
   任何等待 `AssetHashUpdated` 的实现都会永久卡在"待计算"。
2. **未知事件类型不要用"不 ACK"来处理**。Library 曾经这么设计，会导致游标卡住、
   后续事件全部进缺口缓冲、整条同步停摆。正确做法是推进游标 + 计数 + 告警（见 Library 规范 §3.4）。
3. **Cleaner 的 `FileAssetMap` 没有外键**。删库时 `Files` 会级联删除，但身份映射**刻意保留**——
   否则重新添加同一目录会生成新 `asset_id`，Platform 侧看到"旧资产消失 + 新资产出现"。

## 5. 四份专项文档的适用性

| 文档 | 写于 | 基线 | 现在还能直接用吗 |
|---|---|---|---|
| `AudioBus_Integration_Spec.md` | 1.1 时期 | 协议 1.1 | 职责边界与注册流程仍成立；**Kind、协议版本、方法白名单、探测上报**已变 |
| `DeepSeek_Cleaner_Integration_SOP.md` | 1.0 时期（施工前） | 协议 1.0 | 施工项多已落地且与计划有出入；**表结构、迁移版本、对象路径**已变 |
| `Step5_Library_Integration_Spec.md` | 1.0 时期 | 协议 1.0 | 职责边界仍成立；**SDK 版本、重连、事件处理**有新结论 |
| `ThirdParty_Integration_Guide.md` | 1.0 时期 | 协议 1.0 | 快速开始流程仍成立；**方法数、错误码、生态方法**需补 |

每份文档顶部都加了「现状对照」小节，列明具体差异。**差异以代码为准，不以文档为准。**

## 6. 自查命令

```bash
# 方法总数（应为 47）
grep -c 'public const string' src/WEN.Audio.Contracts/JsonRpcModel.cs   # 含 1 个通知 → 48

# 文档与代码的方法一致性（这条测试会拦住"文档写了代码没有"）
dotnet test tests/Integration --filter "FullyQualifiedName~ApiReference"

# 当前生态快照
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe ecosystem --data E:\WEN_Platform_Catalog
```
