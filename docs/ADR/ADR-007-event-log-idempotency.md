# ADR-007：事件机制（持久化事件日志 + ACK + 幂等）

**状态：** 已接受（2026-10-12）
**决策类型：** 架构/事件

## 问题
如何实现"应用完成操作后其他应用自动获知"，且不丢、不重、可恢复？

## 候选方案
- A. 内存事件总线（广播即忘）
- B. 持久化事件日志 + 轮询/推送消费 + ACK
- C. 文件系统监视（FileSystemWatcher）
- D. 消息队列中间件（嵌入型，如 Rebus/MassTransit）

## 评估
- A 违反"事件不能仅存在于内存"（宪法 6.1）。
- C 只能看文件变化，不知道语义（哪个资产、什么操作），且网络盘/离线盘行为不可靠。
- D 重型依赖，本地单机过度。
- B：事件先落库（单写入者串行）再推送；消费者按 Sequence 拉取 + ACK；重启后从未 ACK 的位置续传。

## 决定
**选 B。关键机制：**
1. **追加式事件日志**：每条事件带全局单调 `Sequence`（SQLite 自增）。事件一经提交即不可变。
2. **投递 = 至少一次**：消费者 ACK 后 Platform 记录 `ConsumerCursor`；重启后续传。**正确性由消费者幂等保证**，不由恰好一次投递保证（本地场景更容易做到消费者幂等）。
3. **幂等键 IdempotencyKey**：事件必带；消费者对同一 IdempotencyKey 不重复执行破坏性动作。
4. **防循环**：事件带 `CausationId`（因果链）+ 消费者回写自身动作产生的新事件时形成因果链，Platform 检测 `CausationId` 闭环即丢弃（LoopGuard）。示范：Library 重命名 → AssetRenamed 事件 → Cleaner 更新索引并回写 AssetIndexed（Causation=原 AssetRenamed）→ Library 收到 AssetIndexed 不触发新重命名。
5. **Sequence 乱序**：消费者以本地已见最大连续 Sequence 为准，缺口等待补齐或标记 OutOfOrderGap（测试覆盖）。

## 不选 A/C/D 的原因
A 丢事件；C 无语义；D 过度工程且与单写入者架构冲突。
