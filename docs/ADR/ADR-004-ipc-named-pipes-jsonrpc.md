# ADR-004：本地通信协议选型（Named Pipes + JSON-RPC）

**状态：** 已接受（2026-10-12）
**决策类型：** 架构/通信

## 问题
跨应用本地通信：Windows Named Pipes 还是 Localhost HTTP API？

## 候选方案
- A. Named Pipes + 自研 JSON-RPC 2.0 帧协议
- B. Localhost HTTP/REST
- C. 两者并存
- D. 引入 gRPC 等框架

## 评估

| 维度 | A Named Pipes | B Localhost HTTP |
|---|---|---|
| 端口冲突 | 无 | 有（需分配/探测） |
| 安全 | `PipeSecurity` DACL 可限当前用户/进程 SID，内核层拒绝 | 需自行实现鉴权，所有本地进程可连 |
| 性能 | 内核复制，低开销 | HTTP 栈开销 |
| 调试难度 | 中（二进制 but 帧为文本 JSON，易抓包） | 低（curl 可测） |
| 跨机/跨语言扩展 | 弱 | 强 |

- D：gRPC 需 HTTP/2 与代码生成，本地单机过度工程。
- C：双栈维护成本翻倍，1.0 无收益。

## 决定
**选 A。**
- 管道名：`\\.\pipe\WEN.Audio.Platform`（版本固定进管道名空间，如 `.v1`；跨大版本用新管道名并行监听）。
- 帧协议：每帧一行 UTF-8 JSON + `\n`；JSON-RPC 2.0（request/response/notification）。
- 最大帧 16 MiB（防畸形输入）；传输层校验由 JSON 解析保证。
- 并发：管道服务器多连接，每连接串行读帧；请求经单写入者串行化（与存储单写入者一致）。

## 未来
若需远程/跨机（V2+），可在同 Contracts 上加 HTTP 适配器——**协议（JSON-RPC 方法集）与传输解耦**正是为此设计。
