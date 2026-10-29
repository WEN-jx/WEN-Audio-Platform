# WEN Audio Platform 1.1 · 测试运行报告

- 运行时间：2026-10-23 15:27:56 +08:00
- 测试根目录：E:\Temp\wen-platform-e2e-20261023-152751
- 夹具规模：9 个合成 WAV

| 工具 | 退出码 | 报告 |
|---|---|---|
| MockLibrary | 0 | mock-library-report.json |
| MockCleaner | 0 | mock-cleaner-report.json |
| EventSimulator | 0 | event-simulator-report.json |
| ThirdPartyClient | 0 | thirdparty-report.json |
| MockAudioBus | 0 | mock-audio-bus-report.json |

**总体结果：全部通过**

---

## 1.2 复测记录（2026-10-29）

命令：`dotnet build WEN-Audio-Platform.slnx -c Release`（0 error、0 条 CS 警告；仅有 NU1900——离线取不到 NuGet 漏洞库，与代码无关），
随后逐工程 `dotnet test <csproj> -c Release --no-build`。共复跑 3 轮全量，均 156/156 通过。

| 工程 | 通过 | 失败 | 合计 | 备注 |
|------|------|------|------|------|
| Unit | 83 | 0 | 83 | 1.1 为 58；新增文件身份 9、任务授权 7、投递 5、检索过滤 4 |
| Contract | 14 | 0 | 14 | 1.1 为 10；新增 v1.2 线格式/方法名/错误码 4 |
| Integration | 30 | 0 | 30 | 1.2 为 20；新增会话生命周期 2、方法登记一致性 4、事件产生路径 4 |
| Compatibility | 5 | 0 | 5 | 断言改为跟随 `ProtocolVersions.Current` |
| Migration | 10 | 0 | 10 | 1.1 为 5；新增备份/恢复/清理 5 |
| Recovery | 3 | 0 | 3 | 失败迁移改为断言 `MigrationFailedException` |
| Concurrency | 2 | 0 | 2 | — |
| Security | 6 | 0 | 6 | — |
| Performance | 3 | 0 | 3 | 结果写系统临时目录并打印到测试输出，不再污染仓库 |
| **合计** | **156** | **0** | **156** | 1.1 为 107；1.2 为 146 |

说明：Integration 为真实 Host + 真实命名管道 + 真实 SQLite + 真实 SDK 进程内链路，
不是 Mock 客户端；Mock 工具（MockCleaner/MockLibrary/MockAudioBus）的通过不计入本表的"真实接入"结论。
