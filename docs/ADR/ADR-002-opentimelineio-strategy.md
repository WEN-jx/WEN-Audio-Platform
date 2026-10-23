# ADR-002：OpenTimelineIO 采用策略

**状态：** 已接受（2026-10-12）
**决策类型：** 外部标准采用

## 问题
Platform 1.0 是否需要时间线引擎 / 是否集成 OpenTimelineIO？

## 候选方案
- A. 1.0 集成 OTIO（Python/C++ 依赖）
- B. 1.0 不集成，借鉴 MediaReference 概念；未来提供 Timeline Interchange Adapter
- C. 不考虑时间线交换

## 评估
- 1.0 的验收主体是 Cleaner↔Library 资产协作，时间线交换属未来 DAW/剪辑软件场景（宪法第十六部分：只保留协议能力）。
- OTIO 是 Python 实现 + C++ 库，引入即引入运行时依赖，收益在未来。
- 但其 MediaReference（引用外部媒体、支持 MissingReference）与我们 AssetReference 设计同构，值得借鉴。

## 决定
**选 B。** 1.0 不集成 OTIO。资产引用模型采用轻量 AssetReference（Asset ID + Location + 内容校验）。`AssetReference` 结构预留 `ExternalMediaRef` 字段用于未来 OTIO 映射。

## 配套
未来 Timeline Interchange Adapter（V2+）职责：WEN 资产 → OTIO MediaReference；OTIO Timeline → WEN 任务输入。Pro Tools/Logic/Reaper/剪映的 SDK 能力在 V2 逐一评估，不做假设。
