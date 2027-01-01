# UNCAD 项目状态

## Status

<a id="module-map"></a><a id="command-map"></a><a id="main-data-flows"></a>
<a id="data-contracts"></a><a id="performance-rules"></a><a id="navigation"></a>

模块与命令见[架构](ARCHITECTURE.md#模块)和[命令矩阵](COMMAND-AUDIT.md)。流程、数据约束及性能要求见[工程规则](ENGINEERING-RULES.md)和[开发手册](DEVELOPMENT.md)。

- 源码版本 `4.0.0`（DLL `4.0.0.10`）。本地修复候选，未发布。[版本定义](../src/UNCAD.Version.props)、[产品标识](../src/UNCAD/Infra/ProductMetadata.cs)和[安装清单](../bundle/UNCAD.bundle/PackageContents.xml)对应 Windows x64、AutoCAD 2022、.NET Framework 4.8。按 D-070 保留单一在线授权发行版。
- 最近一次有发布记录的版本为 [v4.0.0](https://github.com/sumce/UNCAD/releases/tag/v4.0.0)，发布包版本 `4.0.0.0`，源码 `bc9b886`（[PR #74](https://github.com/sumce/UNCAD/pull/74)）。[发布记录](archive/project-context-c3bcfb8.md#status)由 `c3bcfb8` 补记，日期为 2026-12-26（UTC+8）。功能和安装见[用户指南](RELEASE-4.0.0.md)。
- 维护者最后记录的 Windows 当前用户安装为 2026-12-23 的 `3.10.4.2` 评估版。`VerifyUser` 通过，49 个已安装文件与受测包一致。该评估版未做桌面交互检查。尚无 4.0 在该机完成安装和桌面交互验收的记录。官网当前提供的版本也需另行确认。

### 发布包与验证范围

下表和测试结果均引自上述发布记录。两份 ZIP 分别构建，核验时按来源选择摘要。

| 来源 | 字节 | SHA-256 |
| --- | ---: | --- |
| [GitHub 公开包](https://github.com/sumce/UNCAD/releases/download/v4.0.0/UNCAD-v4.0.0.0.zip)，[标签工作流](https://github.com/sumce/UNCAD/actions/runs/51842205338)重建 | 10,834,499 | `92DBD7051F9DF49F43AC2C5E49D14400A1B100B2ED44E6BB9F23615D65C7E6D5` |
| 本地完整发布检查生成的包 | 11,035,940 | `D9C3FBF2C14694F51442E35388EE85C6D8BE00D3DC4D3F3616607184AF1D8D6B` |

维护记录载明，推送标签前本地完整发布检查通过。Debug、Release 和从 GitHub 下载的插件各通过 2,729 项测试，无跳过。
两包另在隔离的 AutoCAD 2022 Core Console 各通过 37 项[解压包自检](../tests/UNCAD.CadIntegration/test-package.ps1)，包括实际加载路径和哈希。
当时的标签工作流只编译、校验和打包发布，使用 Autodesk 引用程序集。[托管测试](HOSTED-TESTS.md)另有范围。
以上结果限于该次发布。升级、中断恢复和回滚只试过临时目录，注册表清理使用替身。未做手动桌面验收或现场图纸验证。

## 待办

- 暂停工程交付和正式发布。复验[工程规则](ENGINEERING-RULES.md)中的机台别名、历史清单冲突、全半角同名回路与替代项。用两个 Windows 进程分别持 SQLite 读写锁，验证空刷新阻断旧计划、重启后仍隔离和有效刷新恢复。按 D-073 验证两个隔离记录只读且 SQLite 被锁时的新刷新意图、拒绝告警和恢复。分别在 U1S、单框、批量和强制部分的首份临时簿写完后推进代次或阻断协调。核对未替换原件、第二份失败回滚、价格注释保留和 BOQ 与 DATA 数量一致。在隔离记录读取失败后原地重试，确认须刷新并重新复核。分阶段硬终止进程，按工程规则核实恢复记录、原件摘要、同目录阻断、人工恢复与外改保护。还须验证 Windows 停用信号、旧版隔离与实际存储拓扑。所有共享通道失效时不得依赖远端知情。
- 本地修复已加入台账来源脱敏、Xmerge 同名块定义比较和发布证据一致性检查。目前只有合成样例和本地模拟。待用 Windows 原生操作记录核对含空格、多扩展名及查询参数的旧记录导出、刷新状态和提交边界。按 D-022 验证同形复用、同包围盒异形隔离、嵌套、保存重开及撤销。无法确认定义等价时会按既有冲突路径重试，可能增加独立块定义。用真实 TRX 与串行自检记录核对[验收检查](RELEASE-RUNBOOK.md)，另验签发来源。

- 在 AutoCAD 2022 用合成 DWG 核对 XSEARCH 受限清单与取消刷新、XLAYOUT 托管标记归属和撤销、Xmerge 逐页拒绝与部分合并。记录源图和目标图写入前后的差异，核对[命令矩阵](COMMAND-AUDIT.md)。

- 本候选的[标签工作流](../.github/workflows/release.yml)仅打包，正式渠道按[发布手册](RELEASE-RUNBOOK.md)核对解压包验收记录。待在 Windows 上验证完整门禁和拒绝路径。用合成样例在 Excel/WPS 复查范围、手工内容及 E55、E150 的显示和重算，在 U1SET 核对新旧分享码、日志脱敏和复核失效。

- 核对本地候选的台账来源、空刷新隔离及毫米标未计量提示。用含空行及宽幅统计页的合成台账复验跨工作表来源和旧库升级，调整表头列序后再次刷新并核对耗时与结果，用仅表头刷新验证旧核对窗口阻断及恢复，再用 `1250mm`、`1255mm`、`1250.5mm` 混合样图逐条核对提示、句柄与总量。下方待办和上方历史发布结果均不能代替本候选的 Windows 验收。
- 在 Windows 的 AutoCAD 2022 桌面，用临时样图核对[结果页导航](RESULT-OUTPUT-NAVIGATION.md)、工作台范围交接、工程量溯源、搜索定位、U1LX 输入与取消。按[开发手册](DEVELOPMENT.md)和[非模态评审清单](FILL-REVIEW-MODELESS.md)记录版本、包来源、操作、结果和未覆盖范围。
- 变更回路配对或清单数量时，按[有效决策](DECISIONS.md)复核 D-056、D-057、D-060。分别验证唯一名称的真实改挂和变更留痕、同名不同上游的隔离，以及单框与批量更新对已确认替代项的持续复用。新提交需独立验证。
- 延期事项见[已知边界](KNOWN-ISSUES.md)。版本与发布证据按[发布手册](RELEASE-RUNBOOK.md)更新，往期记录见[历史快照](archive/project-context-c3bcfb8.md)。
