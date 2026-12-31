# 历史证据与计划

这里按原用途查证。文中的“当前”“通过”“待办”均指记录日期和受测版本。按
[有效决策](../DECISIONS.md)处理行为问题，查[项目状态](../PROJECT_CONTEXT.md)确认版本与待办。
归档文件仍检查链接。外部项目、生成报告名、旧行号与示例需要结合来源判断。

## 发布与验收

- [发布与安装历史](project-context-c3bcfb8.md#status)保留原上下文的版本记录、渠道、包大小、SHA-256、失败与未验项。[原文件](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/docs/PROJECT_CONTEXT.md)与快照行号一致，快照改了开头说明和六个链接的相对路径。
- [XWORK 试用](../XWORK-TRIAL.md)限 3.10.4-dev。3.10.4.2 是 Windows 安装核对记录，D-070 已关闭试用渠道。
- [图框迁移自检](../XFRAME-SELFTEST.md)记录 2026-12-15 基线 `01f68dd` 的实际 Core Console 断言、旧断言反例和边界。它没有覆盖桌面操作。
- [仓库治理取证](../REPOSITORY-GOVERNANCE.md)记录当时的保护设置、受控 PR、3.9.0.2 本地包与模拟晋升。它不能证实今天的设置或生产发布。

## 评审与审计

| 记录 | 适用范围 |
| --- | --- |
| [产品评审](../PRODUCT-UX-REVIEW-2026-12-20.md) → [修复与复测](../PRODUCT-UX-FIXES-2026-12-20.md) | 3.10.1 发布准备。评审的行链接指向 PR #67 的 `7ebf665`，按原编号对照。窗口样本、离屏渲染和 Core Console 分开解读，现场走查仍有空白。 |
| [代码健康审计](../CODE-HEALTH-AUDIT-2026-12-15.md) | 2026-12-15 清理与保留依据，其中提及的旧说明见 [2.9.0](../releases/RELEASE-2.9.0.md)。后续测量按[检查手册](../CODE-HEALTH.md)。 |
| [客户端与服务端审计](../SERVER-CLIENT-AUDIT.md) | 2026-12-15 的客户端 `01f68dd` 和服务端 `d46e79b`。文中的服务端文档路径属于另一仓库。 |

## 设计与旧计划

- [v3 架构草案](architecture-v3-design.md)和[开发计划](development-plan-v3.md)已退役。现行结构见[架构手册](../ARCHITECTURE.md)。
- [连续标注方案](parallel-run-plan-3.0.0.11.md)由 [.zcode/plans/plan-sess_fe035e52-8952-4673-8bef-2ddd38a09cf2.md](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/.zcode/plans/plan-sess_fe035e52-8952-4673-8bef-2ddd38a09cf2.md) 原样移入。按 D-050 与后续修订判定取舍，计划条目不能证明完成。
- 旧 [AGENTS](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/AGENTS.md)、[工具提示](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/CLAUDE.md)和[开发手册](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/docs/DEVELOPMENT.md)可按提交取回。离线用 `git show c3bcfb8:路径`。

## 发布说明

[1.x 与 2.x 逐版索引](../releases/README.md) · [用户入口](../../CHANGELOG.md)

3.x 说明原位归档，保留早期链接和发布示例。现行正式说明由发布脚本、CI、测试及安装包共同按 `docs/RELEASE-X.Y.Z.md` 查找。

[3.0.0](../RELEASE-3.0.0.md) · [3.1.0](../RELEASE-3.1.0.md) · [3.2.0](../RELEASE-3.2.0.md) · [3.3.0](../RELEASE-3.3.0.md) · [3.3.1](../RELEASE-3.3.1.md)

[3.3.2](../RELEASE-3.3.2.md) · [3.3.3](../RELEASE-3.3.3.md) · [3.3.4](../RELEASE-3.3.4.md) · [3.3.5](../RELEASE-3.3.5.md) · [3.3.6](../RELEASE-3.3.6.md)

[3.3.7](../RELEASE-3.3.7.md) · [3.3.8](../RELEASE-3.3.8.md) · [3.4.0](../RELEASE-3.4.0.md) · [3.4.1](../RELEASE-3.4.1.md) · [3.5.0](../RELEASE-3.5.0.md)

[3.6.0](../RELEASE-3.6.0.md) · [3.7.0](../RELEASE-3.7.0.md) · [3.8.0](../RELEASE-3.8.0.md) · [3.9.0](../RELEASE-3.9.0.md) · [3.10.0](../RELEASE-3.10.0.md)

[3.10.1](../RELEASE-3.10.1.md) · [3.10.2](../RELEASE-3.10.2.md) · [3.10.3](../RELEASE-3.10.3.md)
