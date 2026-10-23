# ADR-001：OpenAssetIO 采用策略

**状态：** 已接受（2026-10-12）
**决策类型：** 外部标准采用

## 问题
是否直接采用 OpenAssetIO 作为 WEN 资产身份与解析体系？

## 候选方案
- A. 直接采用 OpenAssetIO 全套（C++/Python 实现 + .NET 绑定）
- B. 不采用，仅借鉴概念
- C. 完全不参考，自研

## 评估
- A：官方实现为 C++ 核心 + Python 绑定，无 .NET 绑定；WPF 桌面应用需引入外部运行时；项目面向 VFX 生产管线，本地单机音频场景非其目标；依赖链与部署复杂度显著上升。
- B：Entity Reference（路径无关身份）、按需 Resolve、Trait 化属性袋三个概念与 WEN 需求高度同构，可零依赖借鉴。
- C：浪费现成的思想资产。

## 决定
**选 B。** WEN 自有 Asset ID 即"Entity Reference"实现；ResolveAsset 即解析入口；元数据 trait 化（来源标记 + 可扩展字段）。**1.0 不引入任何 OpenAssetIO 代码或依赖。**

## 未来
V2+ 可提供 OpenAssetIO Adapter（WEN Manager 插件），让 VFX 工具通过 OpenAssetIO 访问 WEN 库。1.0 数据模型中保留 `ExternalReferences` 扩展位（见数据模型规范）。

## 不选 A 的原因
C#/.NET 项目引入不必要的 C++/Python 依赖，违反宪法 1.7 不过度设计原则；社区 .NET 绑定不存在，等于自建绑定层，维护成本不可控。
