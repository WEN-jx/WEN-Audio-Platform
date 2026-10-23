# ADR-006：资产身份体系（UUIDv7 + SHA-256）

**状态：** 已接受（2026-10-12）
**决策类型：** 核心身份设计

## 问题
Asset ID / Content ID 的生成与管理策略？

## 候选方案（Asset ID）
- A. 路径哈希（路径的 SHA-256）—— ❌ 违反"身份不依赖路径"宪法
- B. 内容哈希作 Asset ID—— ❌ 两个相同内容文件错误合并
- C. UUIDv4—— ✅ 但索引局部性差、无序
- D. UUIDv7（时间有序 UUID）—— ✅
- E. 单调整数（依赖单点分配）—— 与"免协调生成"冲突

## 候选方案（Content ID）
- A. MD5—— 碰撞风险不可接受
- B. SHA-1—— 淘汰
- C. SHA-256—— ✅ **Cleaner 已在用**（FileHash 列实测为 SHA-256），直接对齐

## 决定
- **Asset ID = UUIDv7**（`xxxxxxxx-xxxx-7xxx-...`，48-bit 毫秒时间戳 + 随机）。全局唯一、免协调、按时间排序可索引、路径/文件名/内容变化均不变。
- **Content ID = `sha256:<64hex>`**，另带 `HashAlgorithm` 与 `HashStatus`（Pending/Computing/Computed/Failed）字段——与 Cleaner `FileHash` 可空语义兼容（增量扫描期哈希未回填即为 Pending）。
- 相同内容不同文件 = 不同 Asset ID + 相同 Content ID；**物理合并与否由 Cleaner 去重业务决定，Platform 永不自动合并**（宪法 1.4）。
- 外部匹配策略：文件被外部软件修改/复制时，Platform 不猜测。先按 (Location 路径 + size + mtime) 匹配；不一致 → `PendingVerification` 状态，等待 Cleaner/用户哈希比对确认；**禁止错误合并**。

## 对 Cleaner 的兼容
Cleaner `Files.Id`（自增整数）+ `(LibraryId, FullPath)` 联合唯一键保持不变；接入时新增 `AssetId`（TEXT, UUID 字符串）列做映射（详见 DeepSeek 施工单）。
