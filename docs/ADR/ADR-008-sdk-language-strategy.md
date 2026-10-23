# ADR-008：SDK 语言策略（.NET 优先，协议语言无关）

**状态：** 已接受（2026-10-12）
**决策类型：** API/SDK

## 问题
首发 SDK 语言与协议形态？

## 候选方案
- A. 先定义协议，.NET SDK 首发，后续按需扩语言
- B. 多语言同步首发（Python/C++/C#）
- C. 只做 C#，协议即 C# 类型（.NET Remoting 式）

## 评估
- 首批接入对象是 Windows 桌面（Cleaner WPF/.NET 10，Library 预计 .NET），C# 必须首发。
- C++ SDK 对应未来 AAX/插件宿主（JUCE 生态），Python 对应工具链/测试脚本——都有真实需求但可后置。
- C 把协议和语言绑定，违反宪法"协议必须语言无关"。

## 决定
**选 A。**
1. **协议即 JSON Schema 集**（Contract Package）：对象、事件、任务、错误码全部有 Schema；这是唯一权威定义。
2. **C#/.NET SDK 首发**：`WEN.Audio.SDK`（net10.0），封装连接、注册、资产 API、事件订阅、任务 API、错误映射、兼容检查。
3. **后续语言通过"传输 + Schema"接入**：任何语言实现 JSON-RPC over Pipe 客户端即可接入；官方提供 Python/C++ 的最小示例（1.0 文档给出手动接入指导，V2 出正式 SDK）。
4. SDK 与 Protocol 版本分离：`GetPlatformInfo` 返回协议版本、SDK 兼容范围；客户端启动时调用 `CheckCompatibility`，不兼容明确拒绝而非静默失败。
