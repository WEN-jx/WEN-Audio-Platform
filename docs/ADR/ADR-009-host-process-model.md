# ADR-009：Platform 存在形态（嵌入式库 + 按需单实例 Host）

**状态：** 已接受（2026-10-12）
**决策类型：** 部署架构

## 问题
Platform 以什么形态存在？常驻后台服务？库？还是独立 UI 应用？

## 候选方案
- A. 常驻 Windows 服务/后台进程
- B. 嵌入式库 + 单实例 Host 进程（首个应用拉起，引用归零自动退出）
- C. 每个应用各自内嵌 Platform 逻辑（无中心）
- D. 独立 UI 管理应用（用户日常打开的第三个软件）

## 评估
- A：常驻进程常驻内存、开机自启体验差、崩溃面常驻；本地场景无远程需求，常驻无收益（宪法 1.7）。
- B：单实例 Mutex + Named Pipe 服务发现；首应用拉起 Host，末个应用退出后 Host 自动退；无 UI；"Platform 不可用"有明确错误路径（宪法 2.4）。
- C：无中心则无全局事件日志与任务协调，身份体系分裂——等于没有 Platform。
- D：被宪法 1.2 明确否定。

## 决定
**选 B。**
1. `WEN.Audio.Platform` Host：控制台/无界面进程；监听命名管道；持有 SQLite 单写入者。
2. **拉起机制**：任何应用通过 SDK 连接 → 管道不存在 → SDK 尝试启动 Host（同一用户会话）→ 重连（带超时，与 Cleaner 单实例唤醒同款模式，实测可靠）。
3. **退出机制**：Host 空闲（无连接 + 无待分发事件）超时（默认 5 分钟）自动退出；末个应用显式断开时立即评估。
4. **数据目录**：`%LOCALAPPDATA%\WEN Audio Platform\`（Data/Logs/Backups），与 Cleaner 数据目录 `E:\WEN Sound Cleaner Data\` 完全分离、互不写入。
5. 许可证/部署形态保持单文件 exe 可能性（不强行 self-contained，跟随宿主应用运行时策略）。

## 与 Cleaner 单实例的关系
互不干扰：Cleaner 的 `SingleInstanceGuard` 管 Cleaner 自己；Platform Host 有自己的 `Local\WEN.Audio.Platform.Host` Mutex。**Host 不是服务，不修改系统任何全局状态。**
