# UNCAD 结构与模块规矩（V1.1）

状态：2026-11-26 六路只读审计后的结构决策底稿。
范围：只回答“代码怎么分层、模块怎么划、共享能力住哪里”。
不替代：`docs/DECISIONS.md`（业务决策）、`AGENTS.md`（硬约束）、
`docs/DEVELOPMENT.md`（工程细则）。

## 一句话

**依赖只能向下，能力必须横切；命令只做编排，共享能力各有归属。**

## 层契约

| 层 | 可以做 | 不可以做 | 允许依赖 |
|---|---|---|---|
| `Core` | 解析、匹配、规则、规划、格式化、稳定文件格式 | AutoCAD、WPF、WinForms、注册表、网络、进程全局状态 | 无 |
| `Cad` | AutoCAD 实体、事务、选择集、图框/线路适配 | Excel 匹配、业务规则、UI | `Core`；`Infra` 仅日志 |
| `Infra` | 设置、日志、授权、注册表、网络、元数据 | CAD 实体、业务规则、UI | `Core` |
| `Features` | 命令编排、阶段服务、事务边界 | 跨 Feature 内部引用、直接 `new Window`、Excel 解析、CAD 几何算法 | `Core` / `Cad` / `Infra` / `Features.Shared` |
| `UI` | WPF 视图、编辑传入模型 | 读 Excel、扫图纸、业务规则、引用 `Features` | `Core` DTO、UI 契约 |

补充规则：

- `Features` 可以调用 UI，但 **UI 不能反向引用 `Features`**；结果 DTO 下沉到 `Core`。
- `Features.X` 不能引用 `Features.Y` 的内部实现；共享下沉到 `Core`、`Cad` 或
  `Features.Shared`。
- 纯函数可以 `static`；带副作用的服务（设置、日志、授权、CAD 适配、弹窗）
  必须有可替换的接缝。
- `Cad` 不允许 `using UNCAD.Core.Excel`；需要写表时拆成“Core 规划 + Cad 落笔”。

## 语义依赖守卫与存量债务（#19）

层与跨 Feature 依赖的可执行判定由 Roslyn 语义守卫负责（`tools/ArchitectureGuard`，
工作流 `architecture-semantic` 的 job `semantic-guard`）：按真实符号、基类、参数、
字段、调用点识别依赖，PR 与 base SHA 比较出现次数，新增违规失败。`LayerGuardTests`
与 `scripts/check-architecture.ps1` 里的 using 文本规则是迁移期重复门禁；规则归属、
覆盖差异与退役条件见 `tools/ArchitectureGuard/README.md`，这里只记当前债务。

2026-12-15 在 `01f68dd` 的实测（72 条 UA001 / 110 条 UA002 边 / 无模块环）：

| 规则 | 条数 | 位置 | 性质 |
|---|---:|---|---|
| `cross-feature` | 70 | `Features.Fill -> Features.Submit` 58（`FillFeature` 32、`BatchFillUpdateCoordinator` 26）；`Features.Conduit -> Features.Fill` 12（`ConduitFeature`） | 已知结构债（即 `LayerGuardTests.CrossFeatureWhitelist` 的三对文件/模块），非本轮引入 |
| `ui-no-autocad` | 2 | `UI/Wpf/ModalWindowHost.cs` `Show(Window)`（全限定 `Autodesk.AutoCAD.ApplicationServices.Application.ShowModalWindow`） | 语义守卫新暴露的真实债务；旧 using 文本检查漏报；未列为豁免 |

合法/例外：`UI/RibbonBuilder.cs` 的 Autodesk 用法是唯一 `ui-no-autocad` 豁免；
`UI→Core`、`Cad→Core`、`UI→Infra`、`Features.*→UI` 等合法依赖不报违规。
`Cad→Infra` 只有 UA002 边、未启用规则：符号清单含 `Log`/`OperationLog` 与
`Settings`/`ConfigKeys`（`Cad/QuickLine/QuickLineCadService.cs`、`Cad/StyleManager.cs`），
不能直接按“仅日志”放行，仍为存量债。

剩余债务与收口：① 70 条 cross-feature 与 ② 2 条 `ModalWindowHost` 由对应模块按计划
消除，或由维护者明确决定是否把 `ModalWindowHost` 纳入例外；③ #35 已启用
`main-protection` ruleset，必需检查为 `build` + `semantic-guard`；待 `main` 绿
一轮后，删除 `LayerGuardTests` 与文本报告里重复的依赖规则，只保留
`FrameBlockNames_AreFrozenForLegacyDrawings` 与 D-063 体积提示。不得以行数、机械
拆文件或全量迁移项目替代真实解耦（D-063）。

## 模块

| 模块 | 命令 | 入口 | 主要共享能力 |
|---|---|---|---|
| Fill | U1F/U1U | `Features/Fill` | Frame 管线、BOQ 输出、整机门禁 |
| 提交与出图 | U1S/U1DWG/U1PDF/U1BP | `Features/Submit`、`DwgExport`、`PdfExport`、`BatchPlot` | 按[工程规则](ENGINEERING-RULES.md)核对输出范围，U1BP 沿用 D-062 的嵌入与授权边界 |
| 配置与台账 | U1SET/U1DATA | `Features/ConfigCenter` | 编辑设置、显式刷新快照 |
| QuickLine | U1L/U1LX/U1UL/U13D/Xauto | `Features/Unl`、`Features/XAuto` | Route 管线、QuickLine 扫描/标注 |
| Marking | U1Q/U1C/U1R/U1B/U1DT | `Features/Unq`、`Conduit`、`Unr`、`Hose`、`Dimension` | 平行标注、图层治理、几何 |
| Layout | XLAYOUT/Xmerge | `Features/XLayout` | Frame 快照、排版规则 |
| Stat | XSTS | `Features/Stat` | Frame 快照、统计报告 |
| Work | XWORK | `Features/Work` | `Features/Shared/WorkScope` 统一图框与台账快照，`Core/Work` 处理整机覆盖、异常分类和跨机台范围，交接时复核选区 |
| Trace | XTRACE / XDIFF / XCHECK | `Features/Fill` | 复用 WorkScope、FillStatisticsModule 和路线扫描。`Core/Trace` 保存计量依据并比较，`Cad/Frame/TraceTargets` 解析定位对象，`Core/Report` 另存报告 |
| Search | XSEARCH | `Features/Search` | `Core/Search` 关键词与清单匹配，`Cad/Search` 只读快照和三个窗口共用的视图定位 |
| Host | 启动/Ribbon/设置/授权 | `Infra`、`UI` | Settings、Log、License |

模块规则：

- 模块之间不互相 `using`；共享能力下沉到 `Core`、`Cad` 或 `Features.Shared`。
- 每个模块必须有：命令入口、阶段服务、Core 规则、行为测试、文档条目。
- 新增命令必须同步 `CommandIds`、`CommandMethod`、Ribbon、`CommandHelpCatalog`、
  bundle 和注册测试。

## 共享能力归属

| 能力 | 归属 | 当前状态 |
|---|---|---|
| 图框收集 | `Cad/Frame` | `Cad/FrameRegionCollector`，基本正确 |
| 图框身份/内容读取 | `Cad/Frame` | 已下沉：`CadSubmissionReader`、`FrameIdentityReader`、`FillSelection`、`FillSelectionCollector`、`FrameInfoJsonBlockReader` |
| 图框规则/身份键/回路配对 | `Core/Frame` | `Core/Fill` + `Core/Submission` 待收口 |
| 线路扫描/毫米标 | `Cad/QuickLine` + `Core/Route` | 基本正确；`ScanDetailed` 待拆 |
| 原子写 | `Core/IO` | 已完成：`AtomicFileWriter`（6 套替换收敛，含机台缓存） |
| Excel/固定清单/快照 | `Core/Excel` | 正确 |
| 输出布局 | `Core/Submission/OutputLayout` | 正确 |
| 交互弹窗 | `Features/Shared/IUserInteraction` + `UI/Wpf` | Features 直调窗口 54 处待收 |
| 设置/日志/授权 | `Infra` | 正确；`Settings` 缺注入接缝 |

一个能力只能有一个家。发现第二套图框读取、第二套原子写、第二套报表写入，
按结构债处理，不允许“先复制一份再说”。

## 新命令 / 新模块 Definition of Done

1. 入口类尽量保持简洁（约 200 行为人工审查参考），阶段逻辑按实际职责进入独立 Stage/服务。
2. Core 规则有测试，失败分支有测试，注册/帮助/Ribbon/bundle 有契约测试。
3. 不引用其他 Feature 的内部实现；不直接 `new Window`（走 `Features.Shared`）。
4. 共享能力有明确归属；没有新增第二套实现。
5. 文件 800 行、方法 200 行（优先关注超过 120 行的复杂方法）均为非阻断性审查参考（D-063）。`scripts/check-architecture.ps1` 对 Features 文件超过 800 行输出独立警告，不影响退出码或构建；不再维护行数豁免白名单。方法长度、圈复杂度、认知复杂度、职责、耦合和事务边界由代码审查判断，不为减少行数机械拆分。跨层依赖、业务正确性、安全、兼容、性能和回归门禁保持原样。
6. 只更新一个事实源（`docs/PROJECT_CONTEXT.md` 版本状态 / `docs/DECISIONS.md`
   决策 / 本文件结构），不在 README/AGENTS/CLAUDE 里重复。

## 迁移顺序

| 步 | 动作 | 状态 |
|---|---|---|
| 0 | characterization + `SourceContract` trait | 待做 |
| 1a | 纯死代码清理 | **完成**（删除 5 个源文件/1,430 行 + 3 个测试文件；全量 1,882 通过） |
| 1b | 抽 `Core/IO/AtomicFileWriter` | **完成**（BOQ/Submission/DWG/XSTS/XLAYOUT/机台缓存收敛；全量 1,886） |
| 2 | 破 Submit↔Fill 环：共享读取器下沉 `Cad/Frame` | **完成**（`CadSubmissionReader`、`FillCoverageGate`、`FrameIdentityReader`、`FillSelection`、`FillSelectionCollector`、`FrameInfoJsonBlockReader`、`CircuitCoverageGuard`、`FrameCircuitResolver` 已下沉；`DwgExportMachine`/`PdfExportTarget` 下沉 `Core`；环已破，违规 17→3） |
| 3 | `FrameSnapshot` L1/L2 + `FrameScope`；先 XSTS | 待做 |
| 4 | 拆 U1F/U1U 事务链：`Execute`/`Preflight.Build`/`ExecuteCore`/`Resolve` | 待做 |
| 5 | 拆 QuickLine：`ScanDetailed` + 2,177 行主服务 | 待做 |
| 6 | UI DTO / 最小网关 / 守卫 / Core 独立项目 / coverage | 待做 |

约束：每一步先补 characterization，再搬迁；源码字符串契约测试加
`[Trait("Category","SourceContract")]`，重构时过滤，不当行为网。

## 明确不做

- 不重写、不先拆项目、不先改命名空间/目录。
- 不引入 DI 容器；只做 UI、时钟、设置、授权四个接缝。
- 不把纯函数接口化；不把 U1L/U1LX 塞进 `FrameSnapshot`。
- 不在同一次提交里混“搬迁 + 行为变更 + 文档 + 版本号”。

## 审计依据

- 层依赖矩阵、跨 Feature 引用、UI↔Features 环。
- 37 条命令的模块归属与共享能力调用点。
- 315 个源文件 / 67,726 行（1a 清理前基线）的复杂度、死代码、重复实现。
- `FrameIdentity`/`frameinfo_json`/台账快照/回路键/线路扫描/BOQ/输出布局
  的领域契约。
- 1,891 个测试的构成、源码契约、隔离问题与覆盖缺口。
- 授权/原子写/回滚/WebView2/图层/性能/版本门禁等运行时硬约束。
