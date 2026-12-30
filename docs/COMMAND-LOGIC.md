# UNCAD 4.0.9 命令逻辑复核

本轮按程序集反查入口，再核对执行、写入、取消和失败路径。主插件有 44 个注册名，其中包含别名和预设规格。批打组件另有 19 个兼容名和 17 个内部入口。共核对 80 个不同注册名。D-062 规定的 UNCAD 批量打印入口仍为 `U1BP`。

## 优先检查的操作

| 操作 | 能复现的风险 | 修正后如何验收 |
| --- | --- | --- |
| 强制生成部分清单 | 机台上次两条同名回路分别为 12 和 3 米。本次只把其中一条改为 20 米，旧数量可能使结果变成 23 或 32 米。 | 只对明确勾选的机台按本次参与回路重算，结果为 20 米。普通增量仍保留另一条。备注列、分组表头及 DATA 自定义列保留。 |
| 批量选择同名回路 | 取消单框指认会把同批其他合法图框一起挡住。 | 取消只跳过当前框，按剩下的图框重算整机覆盖。全跳过不写入，实际预检错误仍中止。 |
| 交付和失败回滚 | 用户刚另存的同名文件可能被批量失败清理，打印异常也可能损失原件。 | 出图先暂存，更新时验证文件版本。撤回新文件时先隔离再核实归属。冲突时保留外部内容并报告。多张批打按文件提交。 |
| 图号和名称反写 | 预览或取消时可能更改识别基准，原块丢失时可能写到同名块。 | 取消恢复编辑前显示值。优先验证原句柄、所属空间、块及原文字。无句柄旧记录须唯一匹配，提交后才更新基准。 |
| 排版和关联标注 | 旋转的静止框、重叠边界、复制后残留的关联可能造成误移动或误删。 | 只移动参与且归属明确的内容。保留重叠边界上的对象。已关联曲线的数字标注不再当作设备预留删除。 |
| 读图后继续操作 | 重算时改图、连续查询或切图可能使旧请求指向错误对象。 | 工作台、搜索与核量先复核文档、空间和版本。查询桥架后按 F3 只定位命中项，命中不可定位的预留时仍可定位图框。 |
| 签章和快捷键 | 取消后仍保存草稿，图片随升级丢失，修改 CAD 快捷键后才知道冲突。 | 取消不提交。签章数据独立于程序包，兼容旧图。启动不恢复 PGP，手动修改前显示路径和冲突，默认拒绝。 |

## 如何阅读

- **入口**取自编译后的 `CommandMethod`。`UsePickSet` 表示可接收预选，`Modal` 使用默认文档上下文，`Session` 使用会话上下文，`NoHistory` 为内部预览的历史记录标志。
- **验证依据**指向回归用例或复核路径。入口契约核对注册、权限和转发，行为测试计算结果或操作临时文件，WPF 测试使用离屏窗口，宿主自检在 AutoCAD 2022 Core Console 中使用合成图。多个入口可共用同一实现和证据。
- **范围限制**。命令清单不代表 79 次桌面键鼠操作。真实打印机、客户 DWG 和工作簿、生产账号、签章、网络共享及安装配置均未作为本轮测试输入。桌面焦点、图形驱动及物理设备效果需在部署场景复核。
- 复核时采用 [决策记录](DECISIONS.md) 和 [项目说明](PROJECT_CONTEXT.md)。原 [主命令注册矩阵](COMMAND-AUDIT.md) 保留历次规则的来源。下面的组件附录只用于维护检查。

## 工作台与核量

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `XWORK` | `Work` · UsePickSet | WorkScope 扫描当前空间，本机快照经 CircuitMatcher 核对机台 | 可定位、选中或把核对后的图框交给核量、更新、清单及出图命令 | F3 遍历未核齐机台，回车返回核对。切图、改图、台账变化后旧确认失效 | XWORK 宿主自检、100 台 WPF 键盘和双击复核 |
| `XAI` | `XAi` · UsePickSet | 一个图框，预览左侧方形绘图区，手动发送或离线导入 JSON | 核对后指定上游点新建草图，无原图框写入 | 缺值和覆盖冲突不可绘制，取消或重叠回滚 | AiRouteTests、AiWindowTests、AiResponsesTests |
| `XSEARCH` | `Search` · UsePickSet | 读取当前空间或预选中的文字、块、属性，按关键词或多行清单检索 | 只读查找、定位、恢复视图，按用户指令选中结果 | 新查询、关窗、切图和对象变化会使旧定位请求失效。相同文字可有多个对象 | XSearchWindowTests、XSEARCH 宿主自检、20 万字段合成查询 |
| `XTRACE` | `Trace` · UsePickSet | TraceRead 与填图统计共用计算路径，来源按图框与句柄配对 | 只读查看工程量构成，定位明细或所属框，按需导出核对表 | 搜索后只在命中明细间跳转。无定位对象的预留可看所属框，导出保留全部依据 | XTraceWindowTests、TraceQuantityTests、TRACE 宿主自检 |
| `XDIFF` | `Diff` · UsePickSet | 对照上一次图框记录、本次实测和已配对的台账值 | 按变化阈值筛选，按框导航，可查看和导出差额 | 本次读取失败仍保留历史值，不能比较时不把缺值当零或变化 | TraceQuantityTests、TraceReportTests、TRACE 宿主自检 |
| `XCHECK` | `Check` · UsePickSet | 跟踪问题来源，按图框、标注及关联线段核实归属 | 列出需核对项，可定位、选中图框或导出，不修改统计数据 | 多宿主不猜，单个软管属性冲突不吞掉其他有效数量。过期结果须重读 | XTraceWindowTests、TraceTargets、TRACE 宿主自检 |

## 图框、统计与清单

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `U1F` | `UncadFill` · UsePickSet | 重新定义图框，按机台快照和图面建立新计划并复核 | 写属性、清单表、图层和图框记录，符合条件时同步机台清单 | 不恢复旧替代料。唯一合规预留才吸收，已关联的曲线标注保留。回路不全时只更新图框 | CableReserveNewFillTests、CURVE_ROUTE 和 MARKER 宿主自检 |
| `U1U` | `UncadFillUpdate` · UsePickSet | 更新图框，复用本框有效记录和替代料，检查路线、预留及台账 | 复核后更新图框，可批量生成分机台清单并查看各机台结果 | 同名取消只跳过该框，未核齐默认跳过清单。强制仅计本次回路，排除手工列。图层矫正在写事务中 | BoqForcedSelectionTests、FileBatchRollbackTests、TABLE_FILL 宿主自检 |
| `U1S` | `SubmitCurrentFrames` · UsePickSet | SubmitCurrentFrames 读图框清单，整机检查后按机台提交 BOQ | 仅更新清单工作簿及 DATA，按回路身份落列，不改 CAD | 默认缺回路列明后中止，取消或文件冲突不继续覆盖，同名待确认不算齐 | BoqSameNameCircuitTests、BoqWorkbookWriterTests、FileBatchRollbackTests |
| `XLAYOUT` | `ArrangeFrames` · UsePickSet | ArrangeFrames 按最终勾选集调用 CircuitMatcher，再预检静止图框和排版目标 | 单事务移框和维护行标签，整组重复标黄，上游冲突优先标红，待确认标橙 | 重复框全部标出，区分上游冲突与待确认。重叠边界对象留原位，避让静止旋转框，保留其他框标记 | XLayoutSameNameCircuitTests 与 UNCAD_XLAYOUT_SELFTEST 通过 |
| `XSTS` | `Statistics` · UsePickSet | Statistics 分框读身份与清单，XstsReportBuilder 按所选机台核对快照 | 按物理图框逐行展示原始型号和数量，生成回路统计、图框明细和异常图框三张表 | 混选坏框保留有效框清单，待确认不算覆盖，同名文件不替换，定位不写图 | XstsGuidanceOperationTests、同名回路、报表回读及混选宿主断言通过 |
| `UNADD` | `Unadd` · UsePickSet | Unadd 由 StatisticsTextReader 读标注，交 SummationModule 求和 | 按规格归并桥架与线管，电缆毫米折米，按拾取点在一个事务中生成可编辑文字 | 只读人工尺寸覆盖，选点取消不落图，重复长度逐条计，已有汇总不回算 | SummationModuleTests 和 DIMSTAT 宿主自检通过，未实按撤销 |

## 绘线、尺寸与预览

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `U1L` | `UncadLine` · Modal | UncadLine 逐点取用户坐标并换算世界坐标，按段创建直线和毫米标 | 每段独立提交，创建线标关联并优先写入电缆图层，缺层时自动建层 | 重复点忽略，放弃只删上一段，退出保留已画内容，异常清理本轮实体 | 源码契约 DrawingUsesWorldCoordinates 核对坐标变换和重合点防护，未手绘 |
| `UNL` | `Unl` · Modal | Unl 转发到正式绘线入口，沿用同一许可检查、长度校验及文字定位 | 同样逐段写直线和毫米标，图层、样式及关联均由正式入口统一生成 | 没有独立写图分支，撤销仅影响上一段，用户取消后已提交段保留 | 源码契约 LegacyNamesShareTheCanonicalFlow 核对入口转发链，未单独键入旧命令 |
| `U1LX` | `QuickLine` · Modal | QuickLine 选择直线并换算拾取点，按严格端点连通图逐段提示 | 逐段提交手填或复用值，新增和修改的标注均保留确认标记，拒绝串线 | 跳过不建标，定位不写图，取消保留已写段，解除高亮并按设置恢复原视图 | 宿主回归 UNCAD_LINEENTRY_SELFTEST 验证跳过、复用、确认标记与视图恢复 |
| `UNLX` | `QuickLineAlias` · Modal | QuickLineAlias 调用正式快速标注入口，共用拾取方向和连通分量规划 | 同样按段写入毫米值，重复仅使用当轮成功手填值，旧标失败不新建 | 中部拾取须选择方向，取消保留已完成编辑，旧名不另启第二次记录 | 源码契约 LegacyNamesShareTheCanonicalFlow 核对直接转发，未单独键入旧命令 |
| `U1UL` | `AlignLabels` · Modal | AlignLabels 按图框、选中曲线或文字实体和关联线双重条件确定目标 | 先规划再统一写入，调整距离和角度，保留文字、字高、所在侧及沿线位置 | 旧标仅按位置认领且不补关联，点选重复标不牵连主标，任一规划失败整体退出 | LABEL_ALIGN 宿主自检、AlignmentChecksTheSelectedLabel 与侧向保持回归 |
| `U13D` | `BatchPreview` · UsePickSet | BatchPreview 批量读本地快照，按图框分组并用下游轴位对齐共享轴网 | 只读展示线路、桥架和方向，按实际长度建模，轴距固定为四千八百毫米 | 闭环折点不冒充末端，冲突按轴位回退并提示，缺快照不刷新也不写图 | 逻辑回归 MarkersRequireDistinctOpenEnds 验证闭环、单端定位和缺轴位时的方向标记 |
| `U1DT` | `ConvertDimensionText` · UsePickSet | ConvertDimensionText 筛选当前空间对齐尺寸，读取显示文字与真实方向 | 单事务创建可编辑单行字，保留原尺寸线并隐藏原文字，重复执行不再建字 | 无唯一显示文字时回退原始属性，不重复乘尺寸比例，隐藏尺寸不覆盖新标 | 宿主回归 UNCAD_U1DT_SELFTEST 验证斜向尺寸、正负比例、文字前缀和重复转换 |
| `U1R` | `UncadArch` · Modal | UncadArch 换算拾取点并投影到直线或开放多段线的直线段，计算半圆洞 | 每次点击单独提交，替换直线时将原毫米标和并行标注关联改挂新多段线 | 不接受非共面直线、闭合线、已有弧段和近端点洞位，退出保留已完成洞口 | SemicircleGeometryTests、UNR 宿主自检 |
| `UNR` | `Unr` · Modal | Unr 转发到正式开洞入口，共用直径配置、坐标转换、半圆几何及重挂流程 | 按点击逐个开洞并提交，开放多段线中原有圆弧和分段宽度得以保留 | 原有标注按关联句柄改挂，过短或无效的目标跳过，取消不清除前次洞口 | 源码契约 LegacyNamesShareTheCanonicalFlow 核对共享入口，未单独键入旧命令 |
| `Xauto` | `AutoOptimize` · UsePickSet | AutoOptimize 收集整框和直接选线，按分量规划比例并在最终几何上判交叉 | 确认后一次提交，按实际开洞数报告，端点块随线移动，跨段输出只平移一次 | 含多段线、样条、缺标或无法分类的分量不移动，取消不写，主事务失败回滚 | 逻辑回归 SplineKeepsConnectedLinesFixed 验证样条整组跳过，平移去重另作源码核对 |

## 线管、桥架与软管

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `U1C` | `UncadConduit` · UsePickSet | UncadConduit 读默认管径并经 FindRigidConduit 查清单，允许预选块 | AddRuns 以紫线和两行文字标注每趟，初值 2000mm，另按选区核对软管块 | 默认 20，32 按清单别名匹配 38，缺型号中止，单框有效才扩展软管块 | AnnotationLabelPairTests 实测别名，UNCAD_U1Q_SELFTEST 实测整趟 |
| `U1C20` | `UncadConduit20` · UsePickSet | UncadConduit20 将 20 毫米规格传给 Run，优先取预选或交互选线 | AddRuns 写入 20 毫米清单型号与 2000mm 占位长度，保留 U1SET 管径 | 线偏移零按 15 处理，文字偏移可为零，D 可调整并保存线偏移 | PresetsDoNotChangeDefaultDiameter 源码核对，清单与统计回读实测通过 |
| `U1C25` | `UncadConduit25` · UsePickSet | UncadConduit25 将 25 毫米规格传给 Run，优先取预选或交互选线 | AddRuns 写入 25 毫米清单型号与 2000mm 占位长度，保留 U1SET 管径 | 同类标注回溯原趟，异类输出跳过，缺失成员保留原结果 | PresetsDoNotChangeDefaultDiameter 源码核对，清单与统计回读实测通过 |
| `U1C38` | `UncadConduit38` · UsePickSet | UncadConduit38 将 38 毫米规格传给 Run，优先取预选或交互选线 | AddRuns 写入 38 毫米清单型号与 2000mm 占位长度，保留 U1SET 管径 | 连续线合成一趟，分叉逐段处理，软管块保留原长度 | PresetsDoNotChangeDefaultDiameter 源码核对，清单与统计回读实测通过 |
| `U1C51` | `UncadConduit51` · UsePickSet | UncadConduit51 将 51 毫米规格传给 Run，优先取预选或交互选线 | AddRuns 写入 51 毫米清单型号与 2000mm 占位长度，保留 U1SET 管径 | 取消选择不落图，没有有效趟和可核对块时记录失败 | PresetsDoNotChangeDefaultDiameter 源码核对，清单与统计回读实测通过 |
| `U1Q1` | `UncadTray100` · UsePickSet | UncadTray100 调用 Run，查固定清单中的 100×100 毫米梯形桥架 | AddRuns 生成红色偏移线，首行梯形桥架100Wx100H，次行整趟毫米数 | 按端点容差 1.0 合并，分叉拆分，按绑定毫米标和无标成员图长估算 | AnnotationLabelPairTests 实测规格，UNCAD_U1Q_SELFTEST 实测偏移 |
| `UNQ1` | `Unq1` · UsePickSet | Unq1 直接转入 UncadTray100，沿用原预选与 100×100 毫米桥架规格 | AddRuns 生成红色偏移线，首行梯形桥架100Wx100H，次行整趟毫米数 | 旧名称不读取独立规格，D 修改的是同一桥架线偏移设置 | TrayAliasesForwardToMatchingWidth 源码核对，清单回读实测，未逐个键入别名 |
| `U1Q2` | `UncadTray200` · UsePickSet | UncadTray200 调用 Run，查固定清单中的 200×100 毫米梯形桥架 | AddRuns 生成红色偏移线，首行梯形桥架200Wx100H，次行整趟毫米数 | 合计后取整到 10 毫米，基础偏移零按 15 处理，取消选择不落图 | AnnotationLabelPairTests 实测规格，UNCAD_U1Q_SELFTEST 实测偏移 |
| `UNQ2` | `Unq2` · UsePickSet | Unq2 直接转入 UncadTray200，沿用原预选与 200×100 毫米桥架规格 | AddRuns 生成红色偏移线，首行梯形桥架200Wx100H，次行整趟毫米数 | 异类输出不参与回溯，已有同类成员须完整才重建 | TrayAliasesForwardToMatchingWidth 源码核对，清单回读实测，未逐个键入别名 |
| `U1Q4` | `UncadTray400` · UsePickSet | UncadTray400 调用 Run，查固定清单中的 400×100 毫米梯形桥架 | AddRuns 生成红色偏移线，首行梯形桥架400Wx100H，次行整趟毫米数 | 同类原趟按 SOURCE 和 RUN 回溯，中断回滚，失效成员保留原标注 | AnnotationLabelPairTests 实测规格，UNCAD_U1Q_SELFTEST 实测偏移 |
| `UNQ4` | `Unq4` · UsePickSet | Unq4 直接转入 UncadTray400，沿用原预选与 400×100 毫米桥架规格 | AddRuns 生成红色偏移线，首行梯形桥架400Wx100H，次行整趟毫米数 | 沿用正式入口的取消、零结果和整趟替换逻辑 | TrayAliasesForwardToMatchingWidth 源码核对，清单回读实测，未逐个键入别名 |
| `U1B` | `DrawHose` · Modal | DrawHose 读取直径，CollectPoints 逐点规划首点所在的 UCS 平面 | DrawOutline 生成绿色 U_HOSE 闭合轮廓，可加引线和默认 1500mm 标注 | 取点 Esc 放弃整趟，标注回车仅留轮廓，KIND 为 U1B 的文字排除求和与预留 | UNCAD_HOSE_SELFTEST 实测旋转、平移和裸毫米标，按键分支源码核对 |

## 交付与合并

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `U1DWG` | `ExportDwg` · UsePickSet | ExportDwg 读图框身份，用本地台账按回路键核验，确认后分组横排 | 独立图形库克隆后写入机台目录，批次失败按输出版本恢复原文件 | 同名待确认不计覆盖，部分导出须勾选，禁止目标回写当前源图 | U1DWG 宿主自检、同源路径、同名回路、强制选择与并发回滚 |
| `U1D` | `ExportDwgShort` · UsePickSet | ExportDwgShort 与 U1DWG 共用图框收集、整机核验与机台选择流程 | 用当前选集逐机台输出 DWG，完整机台固定勾选，允许强制部分导出 | 关闭或取消不生成文件，源图同路径中止，未核验另作标记 | 源码核对两入口，别名注册与共用导出回归通过，未单独键入宿主命令 |
| `U1PDF` | `ExportPdf` · UsePickSet | ExportPdf 解析图框和本地快照，核对页序、纸张及比例后逐页出图 | 按机台、合并或逐框生成，整份校验后替换，成功文件独立保留 | 取消不出图，待确认跳过，出图中途外部改写、缺页或白页时不覆盖 | U1PDF 宿主自检、命名、分页校验、冲突与失败保留回归 |
| `Xmerge` | `Merge` · Modal | Merge 只读加载源模型空间，在内存排版并检查克隆，最后写入当前图 | 以单事务导入，发现同名块不兼容时重命名隔离，保留其他布局内容 | 取消或拒绝跳过不写图，失效文件点名，刷新失败保留合并提交记录 | XMERGE 宿主自检、取消、同名块、跨布局与失效路径回归 |
| `U1BP` | `OpenBatchPlot` · Session | OpenBatchPlot → Run → Execute → ShowBatchPlotWindow | 图框批打、合并、拆图，可按操作反写图号、图名及插入目录表 | 结果与原文档绑定，预览互斥。仅在原图框、原字段和扫描值核实后反写，输出先暂存 | BatchPlotIntegrationContractTests、BatchPlotOutputTests、BATCHPLOT_SAFETY 宿主自检 |

## 设置、数据与登录

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `U1SET` | `UncadSet` · Modal | SettingsFeature.Show 打开统一设置，确认后调用 SettingsWindow.Save | 配置集中写入，机台页可单独保存来源并显式刷新 | 关闭记为未提交整页，不撤回已执行的单项操作。保存异常记失败 | CommandAuditTests、CommandRegistrationTests、ConfigKeysTests |
| `U1DATA` | `RefreshMachineData` · Modal | RefreshMachineData 读取用户选择的来源，交刷新协调器 | 读取本地、UNC 或 HTTP(S) 工作簿，成功后替换本机快照 | 无来源提示，重复请求合并。下载或解析失败时继续使用旧快照 | MachineDataRefreshCoordinatorTests、MachineWorkbookSourceTests |
| `U1HELP` | `ShowHelp` · Modal | ShowHelp 从命令目录构建帮助窗口，可检索说明与用法 | 查看公开命令、兼容名、操作条件与设置来源 | 不写图，不要求先登录，不向公开目录添加嵌入组件内部命令 | CommandAuditTests、CommandRegistrationTests、CommandHelpCatalog |
| `U1A` | `UncadAbout` · Modal | UncadAbout 打开关于窗口，显示版本及账号状态 | 只读版本与产品信息，可由用户打开网站或登录 | 关闭不写图，过期用户仍可查看版本及登录入口 | AboutFeature 与帮助、版本契约 |
| `UNC_LOGIN` | `UncadLogin` · Modal | UncadLogin 打开账号窗口，在线检查当前授权 | 登录成功后刷新本机授权状态，账号可在最终验证前已保存 | 过期用户可登录，关闭未完成的登录记取消，不误记成功 | ClientLoginContractTests、CommandRegistrationTests、OnlineLicenseMonitorTests |

## 批打组件兼容入口

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `ZBP_SHOW_PANEL` | `ShowBatchPlotWindow` · Session | ShowBatchPlotWindow → ShowBatchPlotWindowCore → BatchPlotForm | 图框批打、合并、拆图，可按操作反写图号、图名及插入目录表 | 按 Esc 不反写编辑值，图号预览不改扫描基准。图框或文字已变时跳过，避免跨图误写 | BatchPlotSafeCommandTests、BatchPlotEditingTests、BATCHPLOT_SAFETY 宿主自检 |
| `ZBP_RECTANGLE_BATCH_PLOT` | `RectangleBatchPlot` · Session | RectangleBatchPlot → ShowRectangleBatchPlotCore → RectangleBatchPlotForm | 按矩形框扫描，可跨图批打、合并、拆图及在原文档插入目录表 | 按实际目录处理重名，预览互斥。关窗请求停止，已完成的文件保留 | BatchPlotEditingTests、BatchPlotPreviewTests、BATCHPLOT_SAFETY 宿主自检 |
| `ZBP_SINGLE_PLOT` | `SinglePlot` · Session | SinglePlot → SinglePlotCore → PlotterService.Preview / Plot | 框选两角、匹配图幅并记住样式，预览或输出单张 PDF | 预览不写 PDF，打印前统一确认覆盖。手填非 PDF 路径拒绝，出图失败保护旧文件 | BatchPlotOutputTests、BatchPlotSafeCommandTests |
| `ZBP_ADD_TITLE_BLOCK` | `AddTitleBlock` · Modal | AddTitleBlock → AddTitleBlockCore → TitleBlockLibraryStore.Upsert | 读取块及纸张、字段、签章、二维码范围，写入图框库并回读 | 要求世界坐标，同名默认不覆盖，拒绝或取消字段选择不提交，异常提示 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_MANAGE_LIBRARY` | `ManageLibrary` · Session | ManageLibrary → TitleBlockLibraryManagerForm | 管理、导入、导出图框定义，保存前检查重名和数值 | 导入覆盖和删除有确认，取消阻止对应操作，已保存的操作不随关闭撤销 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_SETTINGS` | `ShowSettings` · Session | ShowSettings → SettingsForm → CAD 取样循环 | 保存批打设置，按请求取样比例、图框块名和目录表格式 | 取样前先保存并重新取活动文档，取样取消重开设置，先前保存保留 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_SHORTCUT_SETTINGS` | `ShortcutSettings` · Session | ShortcutSettings → ShortcutSettingsCore → CommandAliasManager.Apply | 手动修改 CAD 快捷键，写前展示 PGP 路径、别名冲突和生效方式 | 默认不写。拒绝不动配置，标记异常或文件已变时停止。首次修改保留原文件备份 | BatchPlotShortcutTests、BatchPlotSafeCommandTests |
| `ZBP_OPEN_CONFIG` | `OpenConfigDirectory` · Modal | OpenConfigDirectoryCore 创建或打开用户配置目录 | 确保用户 AcadBatchPlot 数据目录存在并由系统打开 | 两个入口各核对一次授权，目录不可创建或无法打开时在命令行提示 | BatchPlotIntegrationContractTests、BatchPlotSafeCommandTests |
| `ZBP_THREE_POINT_LIBRARY` | `ManageThreePointLibrary` · Session | ManageThreePointLibrary → ThreePointLibraryManagerForm → CaptureThreePointDefinition | 采集三个文字锚点和识别范围，写入三点库后试识别 | 取消录入不保存，重复锚点询问覆盖或另存，共线降级，试识别失败不回滚 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_SIGNATURE_LIBRARY` | `ManageSignatureLibrary` · Session | ManageSignatureLibrary → SignatureLibraryManagerForm.ShowManager | 管理个人签名图片、有效期和索引，新图片保存在用户数据目录 | 兼容读取旧归档，同名异图需确认。删除前检查引用，索引写失败保留原图 | BatchPlotSignatureStorageTests |
| `ZBP_STAMP_LIBRARY` | `ManageStampLibrary` · Session | ManageStampLibrary → StampLibraryForm.ShowManager | 管理印章图片及共用索引，兼容读取旧安装归档 | 删除需确认，更新索引前保留旧图片和备份，同名异图不静默选取 | BatchPlotSignatureStorageTests |
| `ZBP_SIGN_IMPORT` | `ImportSignature` · Modal | ImportSignature → ImportImage → SignatureLibraryStore.Save | 选择图片、名称、类别和去白底选项，转 PNG 并保存索引 | 取消去白底提示不会导入。保存失败不丢旧图，进程强制终止可能留下未登记图片 | BatchPlotSafeCommandTests、BatchPlotSignatureStorageTests |
| `ZBP_SIGN_SLOT` | `ConfigureSignatureSlots` · Modal | ConfigureSignatureSlots → PromptSignature → TitleBlockLibraryStore.Upsert | 读取世界坐标下已有图框的外框尺寸，换算槽位并替换同名项 | Esc 取消整批未提交输入，回车仍可不绑定，明确结束才保存 | BatchPlotSafeCommandTests，另以模拟输入检查中途取消 |
| `ZBP_SIGN_LIST` | `ListSignatures` · Modal | ListSignatures → SignatureLibraryStore.Load → Editor.WriteMessage | 列出签名、有效期、缺图状态和图框绑定明细，无图形写入 | 无图返回，坏索引可能隔离。只列举已有记录，不把重名异图当作有效签章 | 授权入口契约、BatchPlotSignatureStorageTests |
| `ZBP_ABOUT` | `About` · Modal | About → CadDialog.ShowModal → AboutDialog | 显示 LA 组件版本，点击群号会复制到剪贴板 | 关闭即退出，剪贴板失败改用弹窗显示，无图纸或配置写入 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_INSTALL_RIBBON` | `InstallRibbonTab` · Modal | InstallRibbonTab → BatchPlotHost.SkipInstall → 返回 | UNCAD 宿主下只提示已接管 Ribbon，不安装 LA 选项卡 | 仅独立 LA 可进入安装器，宿主无文档或提示异常也直接跳过 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_RIBBON` | `InstallRibbonTabAlias` · Modal | InstallRibbonTabAlias → BatchPlotHost.SkipInstall → 返回 | UNCAD 宿主下只提示已接管 Ribbon，不安装 LA 选项卡 | 仅独立 LA 可进入安装器，宿主无文档或提示异常也直接跳过 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `ZBP_INSTALL_AUTOLOAD` | `InstallAutoload` · Modal | InstallAutoload → BatchPlotHost.SkipInstall → 返回 | UNCAD 宿主下只提示已统一加载，不写自动加载项 | 仅独立 LA 可进入安装器，宿主无文档或提示异常也直接跳过 | 合同 HostedMode_DisablesUpstreamMenuAndAutoloadInstallers |
| `ZBP_UNINSTALL_AUTOLOAD` | `UninstallAutoload` · Modal | UninstallAutoload → BatchPlotHost.SkipInstall → 返回 | UNCAD 宿主下只提示已接管加载，不移除自动加载项 | 仅独立 LA 可进入安装器，宿主无文档或提示异常也直接跳过 | 合同 HostedMode_DisablesUpstreamMenuAndAutoloadInstallers |

## 批打组件内部入口

| 命令 | 注册方法与标志 | 执行路径 | 主要影响 | 取消、冲突和边界 | 验证依据 |
| --- | --- | --- | --- | --- | --- |
| `_ZBP_INTERNAL_SHOW_PANEL` | `ShowBatchPlotWindowLegacy` · Session | ShowBatchPlotWindowLegacy → ShowBatchPlotWindowCore → BatchPlotForm | 图框批打、合并、拆图，可按操作反写图号、图名及插入目录表 | 按 Esc 不反写编辑值，图号预览不改扫描基准。图框或文字已变时跳过，避免跨图误写 | BatchPlotSafeCommandTests、BatchPlotEditingTests、BATCHPLOT_SAFETY 宿主自检 |
| `_ZBP_INTERNAL_RECTANGLE_BATCH_PLOT` | `RectangleBatchPlotLegacy` · Session | RectangleBatchPlotLegacy → ShowRectangleBatchPlotCore → RectangleBatchPlotForm | 按矩形框扫描，可跨图批打、合并、拆图及在原文档插入目录表 | 按实际目录处理重名，预览互斥。关窗请求停止，已完成的文件保留 | BatchPlotEditingTests、BatchPlotPreviewTests、BATCHPLOT_SAFETY 宿主自检 |
| `_ZBP_INTERNAL_SINGLE_PLOT` | `SinglePlotLegacy` · Session | SinglePlotLegacy → SinglePlotCore → PlotterService.Preview / Plot | 框选两角、匹配图幅并记住样式，预览或输出单张 PDF | 预览不写 PDF，打印前统一确认覆盖。手填非 PDF 路径拒绝，出图失败保护旧文件 | BatchPlotOutputTests、BatchPlotSafeCommandTests |
| `_ZBP_INTERNAL_PREVIEW` | `InternalPreview` · NoHistory | InternalPreview 与面板的 RunInternalPreview 共用授权检查 | 面板在原文档命令上下文预览，独立键入不领取其他窗口的请求 | 切图或授权失败时清理状态，仅归还本次打开的临时文档，保留用户选中的第三张图 | BatchPlotPreviewTests、模拟宿主切图与失败恢复 |
| `_ZBP_INTERNAL_ADD_TITLE_BLOCK` | `AddTitleBlockLegacy` · Modal | AddTitleBlockLegacy → AddTitleBlockCore → TitleBlockLibraryStore.Upsert | 读取块及纸张、字段、签章、二维码范围，写入图框库并回读 | 要求世界坐标，同名默认不覆盖，拒绝或取消字段选择不提交，异常提示 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_MANAGE_LIBRARY` | `ManageLibraryLegacy` · Session | ManageLibraryLegacy → ManageLibrary → TitleBlockLibraryManagerForm | 管理、导入、导出图框定义，保存前检查重名和数值 | 导入覆盖和删除有确认，取消阻止对应操作，已保存的操作不随关闭撤销 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_SETTINGS` | `ShowSettingsLegacy` · Session | ShowSettingsLegacy → ShowSettings → SettingsForm → CAD 取样循环 | 保存批打设置，按请求取样比例、图框块名和目录表格式 | 取样前先保存并重新取活动文档，取样取消重开设置，先前保存保留 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_SHORTCUT_SETTINGS` | `ShortcutSettingsLegacy` · Session | ShortcutSettingsLegacy → ShortcutSettingsCore → CommandAliasManager.Apply | 手动修改 CAD 快捷键，写前展示 PGP 路径、别名冲突和生效方式 | 默认不写。拒绝不动配置，标记异常或文件已变时停止。首次修改保留原文件备份 | BatchPlotShortcutTests、BatchPlotSafeCommandTests |
| `_ZBP_INTERNAL_OPEN_CONFIG` | `OpenConfigDirectoryLegacy` · Modal | OpenConfigDirectoryCore 创建或打开用户配置目录 | 确保用户 AcadBatchPlot 数据目录存在并由系统打开 | 两个入口各核对一次授权，目录不可创建或无法打开时在命令行提示 | BatchPlotIntegrationContractTests、BatchPlotSafeCommandTests |
| `_ZBP_INTERNAL_THREE_POINT_LIBRARY` | `ManageThreePointLibraryLegacy` · Session | ManageThreePointLibraryLegacy → ManageThreePointLibrary → ThreePointLibraryManagerForm → CaptureThreePointDefinition | 采集三个文字锚点和识别范围，写入三点库后试识别 | 取消录入不保存，重复锚点询问覆盖或另存，共线降级，试识别失败不回滚 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_SIGNATURE_LIBRARY` | `ManageSignatureLibraryLegacy` · Session | ManageSignatureLibraryLegacy → ManageSignatureLibrary → SignatureLibraryManagerForm.ShowManager | 管理个人签名图片、有效期和索引，新图片保存在用户数据目录 | 兼容读取旧归档，同名异图需确认。删除前检查引用，索引写失败保留原图 | BatchPlotSignatureStorageTests |
| `_ZBP_INTERNAL_STAMP_LIBRARY` | `ManageStampLibraryLegacy` · Session | ManageStampLibraryLegacy → ManageStampLibrary → StampLibraryForm.ShowManager | 管理印章图片及共用索引，兼容读取旧安装归档 | 删除需确认，更新索引前保留旧图片和备份，同名异图不静默选取 | BatchPlotSignatureStorageTests |
| `_ZBP_INTERNAL_ABOUT` | `AboutLegacy` · Modal | AboutLegacy → About → CadDialog.ShowModal → AboutDialog | 显示 LA 组件版本，点击群号会复制到剪贴板 | 关闭即退出，剪贴板失败改用弹窗显示，无图纸或配置写入 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_INSTALL_AUTOLOAD` | `InstallAutoloadLegacy` · Modal | InstallAutoloadLegacy → BatchPlotHost.SkipInstall → 返回 | UNCAD 宿主下只提示已统一加载，不写自动加载项 | 仅独立 LA 可进入安装器，宿主无文档或提示异常也直接跳过 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_UNINSTALL_AUTOLOAD` | `UninstallAutoloadLegacy` · Modal | UninstallAutoloadLegacy → BatchPlotHost.SkipInstall → 返回 | UNCAD 宿主下只提示已接管加载，不移除自动加载项 | 仅独立 LA 可进入安装器，宿主无文档或提示异常也直接跳过 | BatchPlotIntegrationContractTests 授权与入口审读 |
| `_ZBP_INTERNAL_PROFILE_RECTANGLE_SCAN` | `ProfileRectangleScan` · Modal | ProfileRectangleScan → RunProfilePass → RectangleFrameScanner.ScanScope | 对模型和全空间做三次扫描分析，写临时性能报告，不写图 | 无图或扫描异常写入报告，分析结束释放资源。目录不可写时提示失败 | BatchPlotOutputTests、BatchPlotSafeCommandTests 和扫描路径审读 |
| `_ZBP_INTERNAL_VERIFY_RECTANGLE_BATCH` | `VerifyRectangleBatch` · Modal | VerifyRectangleBatch → RunPaperDetectionCases → RunDrawingScanCases | 在独立内存数据库写三组样例并扫描，报告写临时目录 | 释放独立内存数据库，写报告失败时提示统计结果，重复运行不覆盖先前报告 | BatchPlotSafeCommandTests、BATCHPLOT_SAFETY 的 13 项纸张和 3 项扫描检查 |
