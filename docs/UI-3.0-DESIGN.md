# UNCAD 3.0 UI 设计语言（D-038）

所有 3.0 窗体遵循本文。改本文 = 改设计契约，需与决策文档同步。

## 技术底线（不可协商）

- WPF + WPF-UI（lepoco）4.x，Fluent 风格；net48 唯一目标。
- 主题字典**按窗口合并**（`UiShell.ApplyFluentTheme`），绝不写
  `Application.Current` —— AutoCAD 进程的 WPF Application 属于 CAD 自己，
  污染它等于改 CAD 的界面。
- 模态弹窗一律走 AutoCAD 宿主 API（`Application.ShowModalWindow`），
  保证窗口置顶于 CAD、随文档关闭。
- 窗体仍然只编辑传入模型，返回用户决定；不读 Excel、不扫图纸。

## 设计令牌（Design Tokens）

| 令牌 | 值 | 用途 |
| --- | --- | --- |
| 主字体 | Microsoft YaHei UI, Segoe UI | 全部界面文字 |
| 等宽字体 | Cascadia Mono, Consolas | CABLE_INFO 公式、编码、句柄 |
| 间距网格 | 8 / 16 / 24 / 32 | 卡片内边距与区块间距只用这四档 |
| 卡片圆角 | 8 | `ui:Card` 默认，不自定义 |
| 强调色 | 系统强调色（WPF-UI 主题） | 主按钮、选中态、进度 |
| 状态色 | InfoBar 四级语义色 | 成功/信息/警告/错误，不自造颜色 |
| 深浅色 | U1SET「界面与启动」窗体主题（浅色默认 / 深色 / 跟随 Windows 应用模式），键 `UNC_UI_THEME` | 窗口级资源合并，全部生产窗体同步切换；不触碰 AutoCAD 自身界面 |

## 布局模式（每个窗体归入一种）

- **P1 导航枢纽** —— 左 `NavigationView` + 右内容页，页内卡片纵向滚动。
  适用：设置中心（10 页归位）。
- **P2 工作台** —— 顶部上下文条（机台/图纸/胶囊标签）+ 中部 `DataGrid`
  + 底部操作条（说明文字在左，主按钮右下）。
  适用：清单评审、批量确认、Xmerge、XLayout 选择、XSTS、机台选择、
  目录选择（批量/电缆）、更新对比。
- **P3 事务确认** —— 单表格 + 醒目后果说明（InfoBar）+ 主/次按钮右下；
  破坏性操作必须用警告色 InfoBar 明说影响范围。
  适用：设备内预留、配置分享预览、XLayout 汇总。
- **P4 聚焦输入** —— 窄窗（≤460px）、大主按钮、最少输入项。
  适用：登录、在线授权。
- **P5 内容阅读** —— 文档流 + 目录侧栏；帮助/更新日志可走 WebView2（只读，
  低风险位），3D 预览维持 D-025。
  适用：帮助、更新日志、U1L3D 预览。
- **P6 瞬时提示** —— 启动画面等一次性窗口，无交互。

## 交互原则

1. **不打断命令**：命令行/选择进行中绝不抢焦点弹窗（2.9.0.7 的教训）。
2. **ESC = 取消**，永不销毁用户已完成的输入数据（与 D-036 同精神）。
3. 表格必须可键盘操作：Enter 确认行、方向键移动、F2 编辑。
4. 主按钮永远右下；一处窗体只有一个 Primary。
5. 窗口尺寸/位置记忆走既有 `ConfigKeys` 机制，不新增存储路径。
6. 权威校验永远在"确认"按钮里做，控件级校验只给即时反馈（无头测试
   CellValidating 不触发的教训）。

## 21 个窗体的迁移归位（2.11.0 全部完成）

| 窗体 | 模式 | 状态 |
| --- | --- | --- |
| BatchFillConfirmationWindow | P2 | ✅ 2.11.0 |
| DeviceReserveWindow | P3 | ✅ 2.11.0 |
| XLayoutSummaryWindow / BatchUpdateResultWindow / DwgExportResultWindow / PdfExportResultWindow / XLayoutSelectionWindow | P2 | ✅ 2.11.0 |
| XstsWindow / XmergeWindow | P2 | ✅ 2.11.0 |
| OnlineLicenseWindow / ClientLoginWindow | P4 | ✅ 2.11.0（WebView2 用 WPF 控件） |
| CommandHelpWindow / UpdateNotesWindow（+共用 VersionNotesView） | P5 | ✅ 2.11.0 |
| U1L3DPreviewWindow（内容维持 WebView2，D-025） | P5 | ✅ 2.11.0 |
| StartupSplashWindow（保守迁移，时序零改动） | P6 | ✅ 2.11.0 |
| AboutWindow | P7 | ✅ 2.11.0 |
| SettingsWindow（11 页导航枢纽 + ConfigSharePreviewWindow） | P1/P3 | ✅ 2.11.0 |
| FillReviewWindow + ManualListItemWindow | P2/嵌入 | ✅ 2.11.0 |
| Batch/CableCatalogSelectionWindow | P2 | ✅ 2.11.0 |
| MachinePickerWindow / FillUpdateCompareWindow | P2 | ✅ 2.11.0 |

迁移纪律执行记录：一窗体一提交（新窗体上线 + 旧文件删除 + 测试改写同批），
21 个窗体全部按此完成；全量门禁 1267/1267。

### 遗留的 WinForms 基础设施（3.8.0 已清理）

DpiAwareForm 已删（零派生）。3.8.0 结构清理已删除 UiKit、DialogLayout、
BrandMarkControl 以及 UiKitTests/DpiScalingContractTests；UiTheme 仍被
RibbonIconFactory、StartupSplashWindow 的色板/字体引用，暂留。

迁移纪律：一窗体一提交（新窗体上线 + 旧文件删除 + 测试改写同提交）；
每完成一批跑全量门禁；中途可停，WinForms 与 WPF 过渡期共存但不新增
WinForms 窗体。

## UX 工作台专项（Epic #6 / UX-001..UX-016 落地记录，2026-12-15）

本专项不改变命令集合、CAD 业务结果、配置兼容性与上游 LA 批量打印的独立运行；
不改版本号与 `docs/PROJECT_CONTEXT.md`/`DECISIONS.md`。新增的持久化键只有
`UNC_UI_THEME`（纯界面偏好，不参与配置分享白名单）。

### 1. 主题解析（UX-001）

- 唯一解析入口 `UI/Wpf/UiThemePreference.cs`：`light`（默认）/ `dark` / `system`
  （读 Windows `AppsUseLightTheme`）；未知/空值回落 `light`，注册表异常回落浅色。
- 所有生产窗体（28 个 `ui:FluentWindow` XAML 窗口）构造时调用
  `UiShell.ApplyFluentTheme(this)`，由 `UiShell` 按窗口解析并合并主题；
  `ApplyFluentTheme(Window, ApplicationTheme)` 显式重载保留给截图/测试。
  主题字典仍只进 `window.Resources.MergedDictionaries`，不写 `Application.Current`。
- 「跟随 AutoCAD 主题」本轮不采用：AutoCAD 深/浅色来自其自身配置，与 Windows
  应用模式不保证一致；读 CAD 注册表属于未验证的宿主耦合，需单独决策。
- 对比度门禁：PrecisionLight/Dark 的正文、次级文字、强调色与四级状态前景/底色
  均须 ≥ WCAG AA 4.5:1（`UiRegressionGateTests.PrecisionTokens_MeetWcagContrastInBothThemes`）。

### 2. 窗口与 DPI 适配（UX-011）

- `UiShell.AdaptWindowToWorkArea(window, Rect)` 为可测试核心：窗口尺寸钳制到工作区
  92%（不低于 320×240），超大 MinWidth/MinHeight 先收进工作区；`SizeToContent`
  对应边不碰；显式 Left/Top 不挪动，未定位的 Manual 窗口居中。
- 回归：1366×768（扣 40px 任务栏）与 150% 缩放等效 DIP 工作区（约 911×485）下
  尺寸与最小尺寸均不超出工作区；所有生产窗体 MinWidth ≤ 960、MinHeight ≤ 600。
- 多显示器沿用 `SystemParameters.WorkArea`（主屏工作区）钳制，未在真机多屏环境
  验证；窗口尺寸/位置记忆**本轮未采用**：需要新的持久化键与多屏/失效位置校验，
  直接记忆会引入跨运行陈旧位置与测试污染风险，列为后续项。

### 3. 统一进度与安全取消契约（UX-003 / UX-004）

- `ProgressWindow` 新增：真实阶段（`SetStage`）、耗时（自动计时，`mm:ss`/`h:mm:ss`）、
  ETA（仅在完成 ≥3 项且已耗时 ≥2 秒时展示，总量未知/已完成隐藏）、
  警告/失败计数（`ReportIssues`，失败用危险色）、锁等待（`SetLockWait`，明确
  “尚未开始写入”且恢复进度后自动清除）、不确定态（`SetIndeterminate`）。
- 不宣告成功：进度窗本身只描述正在发生什么，绝不显示“成功/已完成”；最终结果只由
  结果页与操作记录给出。用户点标题栏 X 永远不能关闭进度窗，命令收尾只能
  `CloseByOwner()`；关闭动作不能冒充取消。
- 安全取消先定义边界再开放控件：只有调用方显式 `EnableSafeCancel(边界说明, 回调)`
  才显示取消按钮；点击只触发回调一次并显示“正在取消…”，窗口不关闭；进入提交边界
  `EnterCommitBoundary(...)` 后取消入口永久隐藏/禁用，并明确“提交写入（不可取消）”。
- 接线现状：U1PDF 已接入阶段、逐项警告/失败计数与“整理出图结果”阶段，并记录
  `Transaction=NOT_APPLICABLE`；U1U/XLAYOUT/U1S 的进度与取消接线属于并行 PR 的
  特性文件，本轮未改其事务边界。**不得在未接入真实取消/回滚的写事务上提前暴露取消按钮。**

### 4. 任务与诊断中心（UX-005）

- `OperationLog` 新增（旧 JSONL 行缺字段照常解析）：`operationId`（GUID N）、
  `stages[]`（name/started/durationMs/result，含覆盖全程的“命令执行”阶段）、
  `transactionResult`（`COMMITTED/ROLLED_BACK/FAILED/NOT_APPLICABLE`，只记录业务层
  真实上报值，不猜测）。`OperationLogScope.BeginStage(name)` / `Transaction(result)`
  为调用入口；异常/取消退出时未闭合阶段按整体结果闭合，不留“进行中”假象。
- U1SET「日志与记录」页升级为任务中心：搜索（命令/摘要/明细/操作ID/阶段/输出，
  多词 AND）、按结果筛选（全部/成功/失败/取消）、选中行详情条（操作ID、时间、
  命令/摘要、结果/耗时、事务、阶段、输出、完整明细）、刷新与“导出脱敏诊断”。
  筛选只改界面列表与导出范围，不修改 JSONL，不影响任何业务写入范围。
- 脱敏导出（`OperationDiagnosticExport`）：仅本机 UTF-8 文本，不上传；替换盘符/UNC
  路径、用户目录、用户名、计算机名、登录账号、邮箱；输出路径只保留 kind
  （BOQ/PDF/DWG/…），目录与文件名一律 `<输出文件已脱敏>`；搜索关键词只导出词数。
  命令、阶段、摘要、结果、耗时与诊断明细保留；明细中可能仍含机台/回路名称，
  导出头部明确提示分享前人工确认。
- 未完成：独立命令入口/窗口（复用 U1SET 日志页）；U1U/U1S/XLAYOUT 上报真实
  `Transaction`/结构化覆盖状态（`OperationLogScope` 已就绪，需在各自事务收尾接入；
  cov-rel 的 #32/#34 暂以 `Detail` 前缀记录“整机回路校验=…/提交边界=…”并由详情条与
  搜索可见）。

### 5. 统一 DataGrid 交互与结果页（UX-006 / UX-009）

- `UI/Wpf/TableInteraction.cs`：按列 Binding 路径取单元格文本（支持 `Cells[0].Model`
  这类索引路径）；搜索按空白/逗号拆词全命中；复制为 TSV（表头 + 可见行，
  制表符/换行替换为空格，可直接粘贴 Excel）；模板列不参与搜索/复制。
  只读枚举可见行，不修改 ItemsSource/业务结果/事务写入范围。
- 已接入：XSTS 三个页签（搜索、仅看异常、复制当前页、Ctrl+F/Ctrl+C、上一/下一异常、
  定位图框）；U1U 批量结果（状态徽章、下一步、搜索、仅看异常/跳过、复制、反馈）；
  U1PDF / U1DWG 结果（搜索、仅看失败/跳过（PDF）、复制、反馈）。
  数字列保持右对齐、XSTS 保持冻结列与行高 26、结果窗保持 680–760px 最小宽度。
- U1U 结果页补齐与 U1DWG/U1PDF 一致的状态徽章与下一步指引；U1DWG/U1PDF 的
  “打开输出目录 / 打开所在目录 + 可见错误反馈”沿用 PR #30 的 `ResultOutputActions`。
  失败项重试不开放：U1U/U1DWG/U1PDF 没有独立安全重试语义（重跑命令才会重新预检/
  加锁/提交）；不提供可能造成部分写入被误报成功的“重试”。
- 未统一：BatchFillConfirmationWindow / FillReviewWindow / FillUpdateCompareWindow /
  XLayoutSelectionWindow 各自已有筛选/详情但未改用 `TableInteraction`；列宽/顺序记忆
  未采用（需要每窗持久化键与列标识稳定性校验）。筛选不改变事务写入范围由
  “只过滤视图/复制范围，不修改源集合或业务模型”的结构与测试保证。

### 6. CAD 与表格联动（UX-007）

- 复用既有 XLAYOUT 统计窗模式：`XstsWindow.LocateRequested` 由 `XstsFeature` 注入，
  用图框中心 + `QuickLineCadService.TryCenterView` 平移视图；XSTS 的图框明细与异常
  图框支持双击定位，工具条“定位图框”按当前选中行（机台行取该机台首框、异常行取
  异常句柄）定位；上一/下一异常循环选中可见异常行。
- 只改视图，不改图形，不新增事务；未注入定位回调时按钮禁用；句柄失效/文档切换/
  回调抛异常均显示可见失败原因而不崩溃（测试用注入回调覆盖 true/false/throw）。
- 未验证：真实 AutoCAD 2022 下的视图定位、文档关闭/切换与命令重入时序（本轮无
  真机 CAD 会话）；其他表格（U1U 结果、XSTS 以外）未接定位；XLAYOUT 现有定位实现
  未改动（属并行 PR）。

### 7. 已存在能力核对（不重复实现）

- **UX-008 预检**：U1U 已有整批预检/确认窗（回路完整性、预留、替代、占用），U1PDF
  渲染前做目标/路径/占用预检，U1F 确认窗做字段/容量/固定清单校验，XLAYOUT 选择窗与
  结果报告区分完成度；没有统一跨命令“预检对话框”，需业务层提供统一预检模型，本轮
  不采用。
- **UX-012 U1SET**：已有全局设置搜索、未保存徽标、概览仪表、校验定位、单页恢复；
  配置来源/默认值对比/单项恢复/已修改筛选/基础-高级分层需要配置元数据模型，本轮
  不采用（仅新增窗体主题下拉）。
- **UX-013 命令搜索**：`U1HELP` 已支持按命令/名称/用法/功能/注意事项全字段搜索
  （`CommandHelpCatalog` 单一来源）；不做抢占 CAD 快捷键的全局命令面板/快捷键，
  避免绕过授权与命令生命周期。
- **UX-014 计算依据透明**：`FillReviewWindow` 已展示数据来源说明、实测长度、盘内/
  箱内预留、可编辑设备预留、领线参考值与偏差提醒、实时公式摘要与设备预留下限提示；
  全部值来自传入模型/Core 策略，UI 不重写公式。未新增逐行 provenance 结构。
- **UX-015 视觉层级**：延续 Precision + Fluent 高密度布局（徽章行、下一步指引、
  详情条、错误反馈）；未做整体视觉重设计。

### 8. 16 项处置矩阵

| 项 | 优先级 | 处置 | 证据 / 说明 | 未完成 / 后续 |
| --- | --- | --- | --- | --- |
| UX-001 主题与一致性 | P1 | **已交付（本轮范围）** | `UiThemePreference`、`UNC_UI_THEME`、U1SET 主题下拉、`UiShell` 统一解析、28 窗主题入口源门禁、深浅色对比度门禁 | 跟随 AutoCAD 主题未采用；逐控件令牌手工核对未做 |
| UX-002 LA 批量打印 UI 融合 | P1 | **未采用** | 保留 `vendor/la-batchplot` 独立样式/配置/日志与可升级性；融合需宿主适配层 + 真机验证 | 独立入口、主题/诊断适配、配置不强制迁移 |
| UX-003 统一进度反馈 | P1 | **已交付（进度窗 + U1PDF）** | 阶段/耗时/ETA/警告失败/锁等待/不确定态；`ProgressWindowFeedbackTests`、`PdfExport` 接线 | U1U/XLAYOUT/U1S 阶段与计数接线未改（并行特性文件）；ETA 阈值保守 |
| UX-004 安全取消与回滚反馈 | P1 | **契约 + 控件原语已交付，写事务未接线** | 安全取消回调、提交边界永久禁用、关闭不冒充取消、测试覆盖 | U1U/XLAYOUT/U1S 事务安全点与回滚状态上报未接入；接入前不暴露取消 |
| UX-005 任务与诊断中心 | P1 | **已交付** | OperationId/阶段/事务、U1SET 日志页搜索/筛选/详情/脱敏导出、`OperationLogsPageTests` + `OperationLogTests` | 独立入口；写特性 `Transaction`/覆盖字段接线；明细业务名称需分享前确认 |
| UX-006 统一 DataGrid 交互 | P1 | **已交付（XSTS + 三个结果窗）** | `TableInteraction`（搜索/TSV/键盘/异常筛选）；XSTS/批量结果/PDF/DWG 接线与测试 | 列宽/顺序记忆未采用；BatchFillConfirmation/FillReview/Compare/XLayout 选择窗未统一 |
| UX-007 CAD 与表格联动 | P1 | **已交付（XSTS）+ 复用 XLAYOUT 模式** | 定位回调 + `TryCenterView`、双击/按钮/上一-下一异常、失败可见反馈；源契约测试 | 真机 AutoCAD 定位/切图/重入未验证；其他表格未接 |
| UX-008 统一执行前预检 | P1 | **已存在，本轮不重做** | U1U/U1PDF/U1F/XLAYOUT 各自预检与确认窗；见第 7 节 | 统一跨命令预检 UI/模型未采用 |
| UX-009 统一结果页 | P1 | **已交付** | U1U 徽章/下一步/筛选/复制；U1DWG/U1PDF 既有徽章/下一步/输出导航 + 搜索复制；`ResultWorkbenchInteractionTests` | 共享结果页组件、失败项安全重试、XLAYOUT 汇总未统一 |
| UX-010 Ribbon 重组 | P2 | **未采用** | `RibbonCatalog` 4 组（清单/标注/统计/系统）保留；命令与别名不变 | 需真机分组验证与迁移方案 |
| UX-011 窗口与 DPI 自适应 | P1 | **已交付尺寸钳制与测试；尺寸记忆未采用** | `AdaptWindowToWorkArea(window, Rect)`、1366×768/150% 等效测试、最小尺寸源门禁 | 多屏真机未验证；窗口尺寸/位置记忆、双栏自动折叠未做 |
| UX-012 U1SET 体验优化 | P2 | **已存在基础能力；增强未采用** | 搜索/脏标记/概览/校验定位保留；仅新增主题下拉 | 配置来源/默认值对比/单项恢复/已修改筛选/基础-高级分层 |
| UX-013 命令搜索与快捷操作 | P2 | **已存在（U1HELP 搜索）** | `CommandHelpWindow` 全字段搜索 + `CommandHelpCatalog` 单一来源 | 全局命令面板/快捷键不采用（避免绕过授权/生命周期） |
| UX-014 计算依据透明化 | P1 | **已存在（FillReviewWindow）** | 数据来源、实测/预留/领线/偏差/公式摘要/预留下限；UI 只读模型 | 逐行 provenance 结构未新增 |
| UX-015 视觉层级与布局 | P2 | **部分已存在；本轮不整体重设计** | 徽章、下一步、详情条、错误反馈、高密度表格延续 | 整体视觉体系调整 |
| UX-016 UI 回归门禁 | P1 | **已扩充** | 主题一致性/对比度/DPI/键盘焦点/Automation/实时反馈/空态/大表格（1200 行）/定位回调/脱敏导出；`UiRegressionGateTests` 等 | 真机 AutoCAD 行为、真实多屏、截图人工基线未纳入自动门禁；截图画廊仍为 `UNCAD_UI_SHOTS` 手动运行 |

### 9. 验证与未验证边界

- 已验证：本轮新增/修改测试类与既有 UI/日志/PDF 相关测试（见 PR 证据评论）、
  `dotnet build UNCAD.slnx`、`dotnet test UNCAD.slnx --no-restore` 全量结果、
  hosted `build` 与 `semantic-guard`。
- 未验证（不得声称完成）：AutoCAD 2022 真机下的 XSTS 定位、进度窗在同步命令循环
  中的实时重绘观感、真实多显示器/高 DPI 物理屏、LA 批量打印融合、写入事务取消/回滚。

### U1F/U1U 非模态主评审（D-038 局部扩展）

单框清单确认及批量最终确认使用 AutoCAD 非模态宿主；预检命令返回，不持有读写事务或显式文档锁。确认后由宿主重新进入 CAD 命令上下文，验证文档、空间、工程对象变更、配置、台账快照及授权，再复用原提交路径。其余短时选择及最终差异确认仍保留模态。第一阶段每个 CAD 进程仅允许一个未结束的写入评审；重复执行 U1F/U1U 激活已有会话，图纸或数据发生变化则拒绝提交旧计划。窗口关闭未确认时不写入。详见 `FILL-REVIEW-MODELESS.md`。
