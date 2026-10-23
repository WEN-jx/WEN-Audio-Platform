# ADR-003：UCS 分类兼容策略

**状态：** 已接受（2026-10-12）
**决策类型：** 数据标准

## 问题
WEN 是否强制/兼容 UCS 分类体系？如何映射？

## 候选方案
- A. 强制用户使用 UCS CatID 命名与分类
- B. 完全不兼容 UCS
- C. 内建可选 UCS 目录 + 映射，用户自由

## 评估
- A 违反宪法（不得强制用户使用 UCS 才能使用 Platform）。
- B 放弃行业事实标准，用户从其他库迁移/Catalog 交换时痛苦。
- C：UCS 为公有领域清单（官网已核实，当前 8.2.1/2024-01），可内嵌子集；作为"建议"而非"要求"。

## 决定
**选 C。**
1. Contract Package 附带 `ucs-catalog.json`（UCS 公开清单整理子集，标注来源与版本，供参考）。
2. Library 可据此生成分类建议；所有推断写入 `Category.Suggested`（来源=AI/Imported）。
3. 用户确认 → `Confirmed`（来源=User）；**自动扫描/AI 不得覆盖 User 来源字段**（字段所有权）。
4. WEN 内部分类树独立（`Category` 层级），`UcsCatId` 作为资产可选元数据字段存在，不作层级强制。

## 影响
- 元数据规范中 Category 必须有 `CategorySource` 枚举：User / Imported / AI / Platform。
- 无 UCS 知识的用户使用体验零损失。
