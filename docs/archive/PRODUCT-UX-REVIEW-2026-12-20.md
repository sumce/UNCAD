# UNCAD Pro 产品体验与操作效率评审

2026-12-20 · 评审基线 `7ebf665` · AutoCAD 2022 / .NET Framework 4.8 x64

> 本文保留修复前的现象与复现条件。行链接按[评审基线与原件](README.md#评审与审计)复核。该轮后续处理见[18 项修复和复测结果](PRODUCT-UX-FIXES-2026-12-20.md)。

本次按制图员的实际工作顺序，检查了选机台、绘图标注、检查回路、排版、更新清单、交付文件和出错后恢复。基线是本地发布准备中的源码，版本和安装状态以[3.10.1.0 本地准备记录](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/docs/PROJECT_CONTEXT.md#status)为准。下列结果只适用于这份基线。

**优先解决用户确认的对象与实际处理的对象不一致的问题。** 只重标一段，整趟桥架会缩短。旧标写不进去，图上又多出一个长度。改了机台号，窗口仍能交回上一台。三者都可能给出看似合理的结果，复核成本高于一般的界面卡顿。

## 决策摘要

先按影响排，再看改动量。P1 建议在下一次交付前处理或完成现场复核，P2 放进下一轮效率与可用性改进。S 表示局部校验、文案或样式，M 表示一个流程和配套测试，L 涉及跨层数据、多个窗口或事务。工作量是相对估计，未承诺工期。

| 顺序 | 用户可能遇到的结果 | 证据 | 建议 | 量级 |
|---|---|---|---|---|
| [01](#r01) | 重标一段，5000 mm 桥架变成 2000 mm | CAD 实测 | P1 · 按原整趟重建 | M |
| [02](#r02) | 锁层旧标保留，又生成一个不同的长度 | CAD 实测 | P1 · 更新失败时停在该段 | S |
| [03](#r03) | 输入 M999 却提交了 M001 进入评审 | 窗口实测 | P1 · 输入改变即校验旧选择 | S |
| [04](#r04) | 初始全未选，筛出 2 条却选中 5 条 | 窗口实测 | P1 · 批量操作先应用当前筛选 | S |
| [05](#r05) | DWG 选择允许漏掉完整机台 | 窗口实测、代码 | P1 · 保留全部通过项 | M |
| [06](#r06) | 小屏上清单高度为 0，预留确认区越界 | 布局模拟 | P1 · 把高度优先留给任务区 | M |
| [07](#r07) | 批量预留允许 NaN 进入清单数量，错误行也可能不可见 | 窗口实测 | P1 · 统一校验和定位 | S |
| [08](#r08) | 有 3 框预留需核对，结果显示全部正常 | 窗口实测、代码 | P1 · 分开统计文件结果与提醒 | M |
| [09](#r09) | 批量空清单会清除旧内容，缺少专项确认 | CAD 写表实测、代码 | P1 · 列出将清空的图框 | M |
| [10](#r10) | 无 BOQ 任务仍依赖输出目录，失败后可能给错重试命令 | 代码 | P1 · 有文件任务才预检，按结果给出重试路径 | M |
| [11](#r11) | 千框通配查询占用窗口线程约 4 秒 | 窗口、基准、对照实验 | P1 · 减少重复编译和解析 | M |
| [12](#r12) | 暗色排版树的机台名和回路名难辨 | 窗口实测 | P1 · 修正前景色，补齐辅助名称 | S |
| [13](#r13) | PDF 筛选外仍有 5 框将输出，主动未选又被标红 | 窗口实测、代码 | P2 · 提供明确的出图范围操作 | M |
| [14](#r14) | 同名待确认或选集缺项时，XSTS 先建议补画 | 窗口实测 | P2 · 先核对身份和选集 | S |
| [15](#r15) | 取消、失败或仅入队仍可能记成功，回查数量失真 | 代码、记录组件实测 | P2 · 区分任务终态并分列计数 | M |
| [16](#r16) | 搜索日志也提示未保存，刷新与保存边界不清 | 窗口实测、代码 | P2 · 共用刷新状态和实际配置差异 | M |
| [17](#r17) | 评审失效时关闭后才得到笼统原因 | 代码 | P2 · 提前提示失效原因并保留可复制输入 | M |
| [18](#r18) | 新手难判断哪条命令会清除、移动或保留内容 | 文案与代码 | P2 · 把影响说明移到操作前 | S–M |

**证据读法**　CAD 实测使用隔离的 AutoCAD Core Console 和临时图，调用产品扫描、标注或写表路径。窗口实测使用真实 WPF 窗体和合成数据，直接触发事件或读取渲染后的控件。布局模拟用不同工作区尺寸约束实际窗体。代码项仍需按文末场景验证。未以客户图、真实交付结果或故障率推算损失。

## 现场可先采取的做法

- **重做桥架或穿线管**　选带归属记录的生成偏移线，或选齐该趟所有原线。完成后同时核对几何覆盖与总长。线管的固定默认文字无法证明整趟都在。
- **逐段改长度**　先确认原标注所在图层可写。发现同段有两个长度，先核对原文字和绑定关系，再决定保留哪一个。
- **换机台和排版**　以回路列表上方的已加载机台、当前回路和上游为准，三者与目标不符时不要确认。XLAYOUT 输入后按 Enter 立即应用筛选，等列表更新再点全选，检查底部筛选外已选数量。暗色树难辨时可暂用浅色。
- **交付前**　DWG 混合批确认完整机台仍勾选。PDF 检查已选总数、文件分组和页数，重出多页文件时勾齐要保留的所有页。U1U 保留零预留时另记具体图框，结果页的“全部正常”不足以证明达标。

## 一、绘图和选择正确性

<a id="r01"></a>
### 01　U1Q / U1C 点原线重标会把整趟缩成局部

[U1Q](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Unq/UnqFeature.cs#L106) 和 [U1C](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Conduit/ConduitFeature.cs#L103) 共用整趟标注器。在临时图里建直角相连的两条原线 A、B，长度分别为 3000、2000 mm。两段都没有 U1L 标，按几何长度估算。偏移 15 mm，先选 A+B 做一趟，再用不同对象重做。每种组合从新建原线开始，共 8 组。

| 第二次选择 | U1Q 新标成员 | U1Q 文字 | U1C 新标成员 | U1C 文字 |
|---|---:|---:|---:|---:|
| 生成的偏移线 | A+B | 5000 mm | A+B | 2000 mm |
| 只点原线 A | A | 3000 mm | A | 2000 mm |
| 只点原线 B | B | 2000 mm | B | 2000 mm |
| 原线 A+B | A+B | 5000 mm | A+B | 2000 mm |

四种选择下，旧偏移线均被替换，原始 A、B 都保留。**丢的是新标注对另一段的覆盖。** U1C 的 2000 mm 是设计规定的占位值，所以单看文字会漏查。未继续导出 BOQ，无法据此断定某份交付文件已经少算。

[已接受的 D-050](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L1584) 要求重做任一成员时整趟重建。[来源解析](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Cad/ParallelCurveAnnotator.cs#L633)能从生成物恢复成员，单点原线时只得到该原线。[规划](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Cad/ParallelCurveAnnotator.cs#L154)使用这部分成员，[旧输出收集](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Cad/ParallelCurveAnnotator.cs#L714)却按任一成员命中整趟。

**修复与验收**　规划前按同类、可信的归属元数据反查旧 RUN，补齐并验证全体成员。缺失、冲突或只完成部分重建时保留旧输出并点名原因。不要靠颜色、文字或相邻线猜测。以上 8 组都应保留两段，再加旧成员已删除、其他趟失败、混选与撤销测试。

<a id="r02"></a>
### 02　U1LX 更新失败后又新建，下一次扫描可能仍取旧值

在同一临时图中分区放置 4 条独立原线，保持 U_CABLE 可写。先用生产扫描方法找到线段，再输入 2400 mm，提交后重新打开实体和扫描。

| 初始条件 | 写入返回 | 提交后的文字 | 再扫描 |
|---|---|---|---|
| 原来没有标注 | 成功 | 新标 2400 | 2400 |
| 已关联、旧层可写 | 成功 | 旧标改为 2400 | 2400 |
| 已关联、旧层锁定 | 成功 | 旧标 3000 和新标 2400 | **3000** |
| 仅按位置匹配、旧层锁定 | 成功 | 旧标 3000 和新标 2400 | 2400 |

[更新函数](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Cad/QuickLine/QuickLineCadService.cs#L1028)打开旧文字失败后返回 false，[调用方](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Cad/QuickLine/QuickLineCadService.cs#L1077)继续走新建流程，[命令](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Unl/QuickLineFeature.cs#L92)计作已填写。建议只有原本没有标注时才新建。旧标不可写时报告图层、句柄和处理方法，保留原值并允许跳过。验收时两种锁层情况都应只有旧标，无新增实体，完成数不增加。保持 [D-006](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L1270) 的统计边界。

<a id="r03"></a>
### 03　U1F 改了机台号，旧回路仍可确认

先让 M001 加载并选中主电源，再改输入。输入 `M999`、清空、只留 `M00` 时，确定按钮均可点击，三个样例都返回 `Confirmed=true` 和 **M001**。改成有唯一匹配的 M002 时返回 M002。后续还有清单评审机会，本次停在选择窗，没有向错误机台写图。

![输入框是 M999，摘要仍为 M001，旧行和确定按钮都可用](../assets/review-20261220/picker-staleM999.png)

[文字变更](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/MachinePickerWindow.xaml.cs#L67)更新建议，[确认](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/MachinePickerWindow.xaml.cs#L331)主要检查是否有选中行，[上层](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillMachinePickStage.cs#L40)读取该行。建议输入与已加载 ID 按现有归一化规则不等时，立即清空回路及预览、禁用确认。按钮、回车和双击共用最后一次身份检查。恢复有效输入后再载入，底栏显示“进入评审 · M002 / 主电源 / DP-02”。补测从有效值改为无效值，保留原有等价 ID 处理。

<a id="r04"></a>
### 04　XLAYOUT 有两套可见范围，快慢操作结果不同

- 初始 5 回路全未选。填入 `M-3F-07` 后在 150 ms 延迟刷新前触发全选，刷新完成后可见 2 条、已选 5 条，其中 3 条隐藏。等筛选生效后再全选，已选 2 条。底部确实提示隐藏项，但多选已经发生。[快速操作截图](../assets/review-20261220/layout-delay.png)
- 先点“仅未选”再全选，5 条已勾选的行仍留在“仅未选”列表。[状态截图](../assets/review-20261220/layout-unchecked.png)
- 智能组合下 `AC Rack 2-1` 匹配 1 条，按界面全称提示输入 `"AC Rack 2-1"` 或 `“AC Rack 2-1”` 均为 0。浅色、暗色一致。[分词](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Core/Dwg/XLayoutSelectionFilter.cs#L48)先拆空格，带空格的名称到达[引号处理](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Core/Dwg/XLayoutSelectionFilter.cs#L356)时已被拆散。

**修复与验收**　[批量按钮](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/XLayoutSelectionWindow.xaml.cs#L328)在操作前结清[待执行筛选](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/XLayoutSelectionWindow.xaml.cs#L178)，一次取得可见行，完成后重算状态筛选。改名为“全选当前 2 条”“取消当前 2 条”“反选当前”。保留用户之前有意勾选的隐藏项。按 Enter 后和立即点击应得到同一新增集合。中文和英文成对引号内的空格均保留，覆盖排除词、范围和上游条件。[D-065](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L40)仍是提案，此处依据窗口自己的范围说明及实际状态提出改进。

<a id="r05"></a>
### 05　U1DWG 有完整机台时仍能只导出缺项机台

M001 完整 3 回路，M002 已选 1 回路且缺 DP-04。两行复选框均可用。取消 M001 再选 M002，实际窗口返回的机台集合只有 M002。[混合批截图](../assets/review-20261220/dwg-mixed.png)　[执行层](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/DwgExport/DwgExportFeature.cs#L97)以此集合筛选，并把未勾选的完整机台也计入“未通过/未校验”。本例验证到返回集合，未执行该批文件导出。

**修复与验收**　依 [D-047](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L1531)，确认导出时完整项固定选中，执行层再取“全部通过项 ∪ 显式强制项”。整窗取消仍为零文件。验收默认仅 A，强制后 A+B，取消无输出，全部不完整时仍可明确选取。同步检查[选择窗测试](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/tests/UNCAD.Tests/DwgExportSelectionWindowTests.cs#L71)。

[选择窗](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/DwgExportSelectionWindow.xaml.cs#L45)只拼接前六条缺项，[结果窗](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/DwgExportResultWindow.xaml.cs#L14)只收到已导出的机台。建议结果保留原选择清单，每台显示“已核验导出 / 强制部分导出 / 未校验 / 本次跳过”，缺项可展开和复制。这样交付复核无需再翻命令行。

## 二、清单评审与批量安全

<a id="r06"></a>
### 06　小屏首先挤掉了需要核对的那张表

模拟 1366 × 768 屏幕，扣除 40 物理像素任务栏，按比例换算可用工作区，调用 [UiShell 的适配逻辑](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/UiShell.cs#L107)。下表为 WPF 布局稳定后控件的实际高度，单位为 DIP，即 WPF 逻辑像素。0 表示数据仍在，表格没有可见高度。

| 核对区域 | 100% | 125% | 150% |
|---|---:|---:|---:|
| U1F 清单，3 项未匹配 | 255 | 49 | **0** |
| U1U 清单，含预览、3 项未匹配及图层提示 | 111 | **0** | **0** |
| U1U 清单，已匹配、有零预留提示、无图层提示 | 225 | 91 | **1** |
| PDF 图框列表 | 292 | 158 | 69 |
| XLAYOUT 机台树 | 277 | 143 | 54 |
| XSTS 机台表 | 205 | 75 | 75 |

![150% 等效工作区下，工具栏与警告仍在，U1F 数据表已不可见](../assets/review-20261220/fill-150.png)

**两个不同原因。** [清单页](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/FillReviewWindow.xaml#L175)的工具栏、说明和告警优先占位。预览、分隔条和清单栏加起来最少需要 948 DIP，150% 样例扣除边距后只有 789 DIP。[预留窗](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/DeviceReserveWindow.xaml#L7)按内容决定高度，20 个零值样例在三种尺寸下均为 711 DIP。确定按钮从 y=664 到 696，超出 125% 和 150% 的 582、485 DIP 可用高度。实际桌面能否通过移动窗口补救仍取决于宿主。

**建议的紧凑模式**

1. 按实际可用宽高决定布局。左右栏放不下就切为“清单 / 线路预览”单栏，切换保留选中行、滚动位置和编辑值。大屏保留并排核对，保留 WPF 兜底。
2. 顶部固定一行“机台 · 回路 · 上游 · 未匹配 3 项”。把详细警告折叠到“逐项处理”，当前行错误仍就地显示。保留高频操作，低频操作收进“更多”。
3. 中间列表自适应滚动。底部固定实际影响和确认区，预留窗设置工作区高度上限。窄屏优先保留身份、数值、异常，路径和长说明放到选中行详情。
4. **建议验收线**　上述 3 档工作区和两种主题下，有足够数据时至少可见表头及 3 个完整数据行，键盘能到达最后一行和确认区。再测多屏切换与不同 Windows 缩放，不能只验证窗口外框尺寸。可扩展[现有 UI 测试](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/tests/UNCAD.Tests/UiRegressionGateTests.cs#L28)。

<a id="r07"></a>
### 07　预留输入应拒绝无效数字，又要允许工程师保留零值

| 窗口实测 | 建议与验收 |
|---|---|
| 在批量编辑格输入 `NaN`，确认成功，回传值仍为 `NaN`。单框样例会拒绝，却提示“U1F 电缆长度必须是非负数字或留空”，没有指出 U1U 预留格 | 先校验预留再计算总长，单框、批量和统一值共用有限数检查。拒绝非数字、非有限数、负数和超过 100000 的值。空白仍按 0，0 和 80 可确认，100 恰好达标 |
| 第 42 / 48 行输入错误。程序已选中单元格，画面仍停在第 1–10 行，[截图](../assets/review-20261220/badcell-confirm.png) | 确认失败后滚动到行和列，再聚焦编辑器、选中错误文本。错误信息显示机台、回路、上游 |
| 统一值留空再点“应用到全部”，原先的 0 和 80 都变为 0。界面已写明留空按 0，但没有就地撤销，[示例](../assets/review-20261220/reserve-dark-0.png) | 单行留空规则不变。统一值留空时不批量覆盖，明确输入 0 时显示影响数量。增加“只填零值”和一次撤销，避免覆盖手工值或复制源建议 |

**补测到清单模型。** 样例电缆实测值设为 23 m，盘内预留 3400 mm，业主预留 3000 mm。把批量窗口的返回值按[更新流程](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L230)格式化并调用[电缆总长计算](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Core/Fill/FillReviewData.cs#L415)，总长和电缆清单行数量均为 `NaN`。单框、批量在空白、0、80、100 mm 时分别得到 29.4、29.4、29.48、29.5 m，均拒绝 −1 和 100001。未把无效样例写入 CAD 或 Excel。

[批量解析](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/DeviceReserveWindow.xaml.cs#L134)只做解析与上下界检查，[错误定位](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/DeviceReserveWindow.xaml.cs#L195)选中格后没有滚入视野。[单框](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/FillReviewWindow.xaml.cs#L529)先经[数量校验](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/FillReviewWindow.xaml.cs#L681)拦住异常总长。批量窗由[需复核的图框及复制源建议](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L200)组成，统一填写只作用于窗口内的行。

<a id="r08"></a>
### 08　“BOQ 已生成”和“预留需核对”可以同时成立

给同一机台 3 个有实测电缆的图框构造 0、0、80 mm 的提醒，使用产品的提醒文字，叠加整机通过及文件已生成状态。结果窗显示“需关注 0 台”“结果全部正常”，勾选“仅看异常 / 跳过”后显示 0 行。两条零值提醒在摘要中合并，无法分辨哪两框为零。[结果窗截图](../assets/review-20261220/attention-0.png)

[逐框提醒](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/BatchReserveReminderStage.cs#L21)存入备注，[机台汇总](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/BatchUpdateResultWindow.xaml.cs#L39)按文字去重，[异常识别](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/BatchUpdateResultWindow.xaml.cs#L122)再搜索特定中文词，现有提醒没有命中。

**建议**　保留逐框问题类型、图框句柄、机台、回路、上游和值。摘要、筛选、复制、定位都使用同一批数据。示例应显示“已生成 1 份 BOQ · 1 台 3 框需核对，其中零预留 2 框、偏低 1 框”。点击后看到三行，可定位或复制。保留 [D-061](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L166) 的非阻断提醒，禁止静默补至 100，U1F 保持现有规则。补测全部达标、同名不同上游、同时跳过 BOQ、无实测电缆四种情况。

<a id="r09"></a>
### 09　批量终审应突出“将清空旧清单”

[单框](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillReviewStage.cs#L79)在新清单为空时专门确认。[批量](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L292)检查超容量，经过差异对比和整批确认后[写表](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L568)。[确认行](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdatePreflight.cs#L551)提供清单项数量，缺少专门的清空提示。

**写表实测**　临时 CAD 表有一行表头、两行旧数据 A 和 B。配置从第 1 个数据行开始、只清理 1 行，传入空计划。[写表器](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/CadTableFillWriter.cs#L51)返回 0，提交后重读，A 的前六格从 A0…A5 变为空，B 与表头保留。这个实验验证到写表层。完整批量流程是否得到空计划取决于类别开关、实测状态和补项，尚未端到端复现。

**建议**　已有内容将变为空时，终审显示“将清空 2 个图框的旧清单”，可展开到机台、回路、句柄、原行数。单独确认，默认返回检查。原本为空的表不增加确认。用正常框、已有数据的空计划、原本空表混合测试，取消应整批无写入，确认写入后检查清除范围和表格尺寸。

<a id="r10"></a>
### 10　没有 BOQ 任务时仍可能被输出路径拦住

**代码推演，优先做两项故障测试。**

1. 选择的机台全部缺回路，且都不强制出 BOQ。[批量计划](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L346)可为空，但[预检](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L379)仍调用[创建输出根目录](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Submit/AutomaticSubmissionService.cs#L51)，目录不可用会在 CAD 写入前返回。到[文件写入阶段](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L712)才处理零目标已太晚。参照[单框条件](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillFeature.cs#L245)，零目标时完全跳过文件准备，混合批只预检真实目标。存在输出任务时仍须在 CAD 事务前检查占用、版本和模板。
2. 用户确认强制部分 BOQ 后，[单框](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillFeature.cs#L206)在写入前已说“已生成”，[批量](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L350)也提前准备了成功备注。若 CAD 已提交而文件输出失败，[单框](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillFeature.cs#L605)及[批量](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/Fill/BatchFillUpdateCoordinator.cs#L754)统一建议重跑 U1S。整机校验开启时，[U1S](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Submit/SubmitFeature.cs#L81)会拒绝同一缺项选集。

**建议反馈**　写入前用“计划生成部分 BOQ”。写入后分别报告图纸状态、文件状态、旧文件是否恢复及受影响路径。完整机台可重跑 U1S，缺回路机台先补齐或扩大选集，确需部分清单时重跑 U1U 并再次确认强制生成。回滚不完整时先提示核对备份。保持 [D-034](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L1111)、[D-044](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L903) 和 [D-048](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L1549) 的区别。

## 三、操作效率、视觉和可访问性

<a id="r11"></a>
### 11　千框通配筛选会长时间占用界面线程

**先改筛选。** 在已经打开的真实 XLAYOUT 窗口中，50 台、1000 框、默认智能组合，交替调用 [ApplyFilter](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/XLayoutSelectionWindow.xaml.cs#L321)。预热一轮再测 5 轮，计同步筛选和树重建，未计 150 ms 等待及返回后的绘制。

| 输入 | 可见框 | 窗口同步耗时中位数 |
|---|---:|---:|
| `M001` | 20 | 34.14 ms |
| `C0001` | 1 | 33.29 ms |
| `C00*` | 99 | **4088.72 ms**，5 次范围 3760–4658 ms |
| 清空 | 1000 | 38.39 ms |

**为什么会慢。** [通配匹配](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Core/Dwg/XLayoutSelectionFilter.cs#L241)把已构造的正则作为 `GetOrAdd` 参数，缓存命中前就已承担构造代价。[逐行入口](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Core/Dwg/XLayoutSelectionFilter.cs#L92)还会为每行重复[解析条件并分类机台](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Core/Dwg/XLayoutSelectionFilter.cs#L291)。延长延迟刷新时间无法减少单次计算。

**隔离对照实验**　在临时目录编译原代码与两份局部修改的副本，未改项目。50 个机台 M001…M050 循环分配，1000 回路 C0001…C1000，上游 UP0001…UP1000。每种查询预热、轮换三种实现执行顺序，各测 21 次。下面是纯匹配中位数，单位 ms。

| 智能组合输入 | 命中 | 当前 | 只改缓存按需构造 | 再改为每次查询解析一次 |
|---|---:|---:|---:|---:|
| `C00*` | 99 | 5788.238 | 61.120 | 3.272 |
| `M0* +C0 !M002` | 979 | 139.818 | 15.973 | 2.620 |
| `C0001` | 1 | 10.492 | 10.244 | 1.694 |
| `M001` | 20 | 13.550 | 13.691 | 0.602 |
| 空查询 | 1000 | 9.476 | 9.009 | 0.061 |

每轮逐行比较命中布尔序列，5 个查询在本样本上均一致。通配项的第 95 百分位依次为 6443.636、84.461、4.006 ms。**3.272 ms 只代表临时算法样例，不能当作优化后的窗口耗时。** 建议改用按需构造并为每次查询只解析一次，控制不同输入的缓存上限。若大图仍慢，再考虑对纯数据快照做后台匹配，只应用最新请求，CAD 对象与 WPF 控件留在原线程。

**与 AutoCAD 基准交叉核对**　[项目基准](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/tests/UNCAD.CadIntegration/XLayoutBenchmarkCommand.cs#L191)调用默认 AnyTerm。下表只列分阶段时间，使用毫秒。写入仅含移动实体和事务提交，不包括整个命令。

| 图框 / 机台 | 筛选词与耗时 | 排列计算 | 写入和提交 |
|---|---:|---:|---:|
| 100 / 10 | `C00*`　75.6 | 0.1 | 247.8 |
| 1000 / 50 | `C00*`　7023.1 | 0.7 | 3863.7 |
| 5000 / 100 | `C0001`　129.4 | 4.8 | 20974.7，仅冷样本 |

100 和 1000 框为 3 次热样本中位数。[5000 框基准](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/docs/BENCHMARKS.md?plain=1#L15)换了筛选词，筛选与排列只取两次热样本，不能按框数外推。千框扫描、身份解析、配对分别约 49.0、158.4、1.8 ms。可见排列算法本身优先级低。写入持续数秒时显示阶段、已处理数和事务状态，避免用户误以为无响应而重复执行。不要在不可安全中断的提交阶段承诺取消。

**同类问题**　XSTS 的[搜索](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/XstsWindow.xaml.cs#L153)刷新多张表，[通用匹配](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/TableInteraction.cs#L24)逐列取值。50 机台、8 组材料列，切换机台搜索词 5 次，1000 / 5000 框同步中位数为 46.77 / 124.63 ms。建议生成报告时预先准备可检索文本，优先刷新当前页，切换页时再同步。搜索须保留上游、句柄、动态材料列和原有异常筛选。

**建议验收线**　同机同样本下千框通配窗口同步中位数低于 100 ms，另测 5000 框、普通词、精确词、上游编号、排除词、连续输入和切换区域。保留筛选语义和有意勾选，单独记录从键入到末次渲染的耗时。此为改进目标，不改变发布门禁。

<a id="r12"></a>
### 12　暗色主题下主信息比辅助信息更难辨识

[暗色窗口原图](../assets/review-20261220/layout-dark-0.png)中，机台和回路的实际前景为 `#000000`，树背景为 `#292929`，按相对亮度计算对比度约 **1.44∶1**。旁边图框编号用 `#D6D6D6`，约 10.01∶1。次要文字反而最容易读到。此现象在默认尺寸也存在。

[树模板](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/XLayoutSelectionWindow.xaml#L175)设置了背景和详情字色，标题沿用默认前景，选中画刷又固定为浅色。建议使用[现有主题资源](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/Themes/PrecisionDark.xaml#L28)，一起检查标题、展开箭头、焦点、已选和窗口失焦状态。建议普通正文对比度至少 4.5∶1，错误同时用文字说明。

另用 WPF 自动化接口读取已生成控件。XLAYOUT 筛选框、树上 8 个复选框、U1F 机台及回路筛选、预留统一值的名称为空，树项读出 `UNCAD.UI.XLayoutSelectionNode`。同环境下 [PDF 搜索和行勾选](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/PdfExportReviewWindow.xaml#L117)能读出“搜索图框（Ctrl+F）”“导出图框 4B1”。建议复用后者的标注方式，树项名称加入机台、回路、上游和句柄，确认复选状态可读。这里验证了控件名称，仍需用读屏软件完成一次实际操作。

## 四、交付、回查和新手路径

<a id="r13"></a>
### 13　U1PDF 从筛选到交付，范围和颜色传达了不同含义

1. [筛选截图](../assets/review-20261220/pdf-filter-150.png)中有 8 个候选、7 个有效、1 个跳过。搜索 M002 后列表匹配 2 个，计划仍是 7 页、3 份文件。现有副标题说明搜索只影响显示，[全选有效框](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/PdfExportReviewWindow.xaml.cs#L82)作用于所有有效框，悬停提示也有说明。与 XLAYOUT 的“全选当前可见”并用时，用户需要记住两个规则。
2. [D-068](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L20)规定成功重出会用所勾页面替换同名文件。建议直接写“可见 2 框 · 筛选外已选 5 框 · 将出 7 页 / 3 份”，提供“仅选当前 2 框”和“选全部 7 框”。按文件显示本次选择页数和可选页数，部分重出时突出文件名和未选页不保留。不要把本次候选页数说成磁盘旧文件的总页数。
3. 独立样例有 7 个有效框，仅选 1 个。调用[生产计划器](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/PdfExport/PdfOutputPlanner.cs#L68)后模拟该页成功，结果把其余 6 个主动未选显示为红色“跳过”，要求修复再跑。[结果截图](../assets/review-20261220/subset-0.png)　[结果页](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/PdfExportResultWindow.xaml.cs#L51)应区分主动未选、资格不足、整批中止和出图失败。该例应为“成功 1 页 · 主动未选 6 页 · 失败 0 页”，异常筛选为空。
4. [比例填 0 的小屏截图](../assets/review-20261220/pdf-dark-error-150.png)能看到报错和仍可点的“开始出图”。[最终确认](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/Wpf/PdfExportReviewWindow.xaml.cs#L197)会拦截无效比例。改为输入时同步按钮状态并把原因放在字段旁，恢复有效值立即可用。

**验收**　搜索、排序、隐藏行切换都不改变页序。三种模式分别核对页数和覆盖提示。勾选框被占用时整批不写，主动未选项仍是中性状态。失败保留原文件，结果列表和复制内容保留机台、回路、上游、图框和文件名。

<a id="r14"></a>
### 14　XSTS 应先说明缺的是身份、选择范围还是图纸

用实际报告构造器及窗口验证了三种情况。

| 条件 | 当前结果 | 建议的首要动作 |
|---|---|---|
| 同机台两个同名回路，分别为 DP-01、DP-02，选中一个没有可用上游的 AF1 | 缺 1、待确认 1，却先建议补画 | 先定位 AF1，核实上游和回路身份，再重新统计 |
| 仅选中两条中的一条有效回路 | 同样建议补画 | 先扩大选集或补选已有框，核实确实未绘制后再补画 |
| 一个应有回路已有覆盖，同时多出重复框 | “完整 1 台”与“重复图框 1”同时成立 | 显示“覆盖已齐 · 重复 1 框待核对”，保留原计数 |

[待确认截图](../assets/review-20261220/pending-0.png)中“已选、缺少、待确认”三处还重复同一长句。[指引判断](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/XstsWindow.xaml.cs#L31)先判断缺少，再判断待确认。建议同一原因只显示一次，依次检查台账可用性、身份待确认、选集范围、真实缺口。沿用 [D-057](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L598) 现有身份匹配，不猜同名回路、不恢复已移除的全图未绘制扫描。

<a id="r15"></a>
### 15　操作记录要能回答“完成了什么”

- **终态。** [命令基类](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Cad/CommandBase.cs#L31)对正常返回且未延期的命令调用完成，[操作记录](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Infra/OperationLog.cs#L593)只保留首次结束结果。U1PDF 的[用户取消](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/PdfExport/PdfExportFeature.cs#L79)、[文件锁定](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/PdfExport/PdfExportFeature.cs#L86)等路径直接返回，[渲染结果](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Features/PdfExport/PdfExportFeature.cs#L139)也未按失败数设置操作终态。按代码这些分支可能记成 SUCCESS。U1S、U1DWG 已有显式取消或失败的分支，不宜整批概括。
- **数量。** [登记方法](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Infra/OperationLog.cs#L551)按机台和回路名组合去重，结果显示为[机台/回路数](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/SettingsWindow.xaml.cs#L1299)。在重定向的临时操作记录中，模拟 PDF 两次登记同机台同名回路，计数为 1，无法区分两个上游。按 [DWG 登记顺序](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/DwgExport/DwgExportFeature.cs#L132)先登记机台，再登记两条不同名回路，读回计数为 3。单独模拟先完成后取消，结果仍为 SUCCESS。
- **交付回查。** 建议分列机台、已确认回路、待确认图框和实际文件数。复用既有身份规则按需计算，未解决的同名项保留图框句柄。结果窗与复制行显示上游，避免回查时再次靠名称猜测。

**验收**　覆盖用户取消、前置校验失败、文件被锁、部分输出、全部失败、全部成功 6 条路径。窗口、命令行和日志对本次实际写出数量及失败原因应一致。可保留现有状态枚举，部分成功时明确保留已成功文件和失败明细，避免为每个功能扩展一套状态。

<a id="r16"></a>
### 16　U1SET / U1DATA 需要同一份可理解的刷新状态

**窗口实测**　打开设置时没有未保存标记，在操作记录搜索框键入文本后标记出现，清空搜索仍保留。[全页事件监听](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/SettingsWindow.xaml.cs#L189)把临时筛选也当作设置修改。建议仅比较可保存的设置字段和打开时的值，排除日志、搜索、导航和状态展示。修改后还原应消除标记。

**代码推演**　[设置页刷新](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/SettingsWindow.xaml.cs#L893)会先保存来源再异步处理，即使用户随后取消设置也已生效。成功时更新快照状态，未在同一处刷新[概览](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/UI/Wpf/SettingsWindow.xaml.cs#L584)。[U1DATA](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/ConfigCenter/MachineDataRefreshFeature.cs#L23)通过[独立协调器](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Infra/MachineDataRefreshCoordinator.cs#L40)排队，命令返回时刷新可能未结束，失败或沿用旧快照的详情只进入后台日志。两入口没有共用同一个进行中标记，未实测并发覆盖或网络故障。

**建议**　保留用户显式刷新行为，把按钮改为“保存来源并刷新”。两个入口复用同源任务，显示数据源简称、快照时间、有效回路数及“刷新中 / 已更新 / 使用旧快照 / 无可用数据”。切换来源时仅更新当前来源对应的状态，旧任务结束不得覆盖新结果。命令记录区分入队与最终成功。模拟旧请求后完成、失败保留旧快照、关闭设置窗三种情况。继续遵守下载限定，不做启动刷新或绘图时联网。

<a id="r17"></a>
### 17　非模态评审应尽早提示“本次计划已失效”

可以边看 CAD 边核对清单是现有优势。[会话](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillReviewSession.cs#L136)收到影响计划的数据库变化后标记失效，普通视图导航已排除。[关闭窗口后](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Fill/FillReviewSession.cs#L195)还会检查图纸、配置、台账和正在执行的命令。用户可能在已失效的计划上继续编辑，最后才得到合并原因。

**建议**　区分暂时不可提交和必须重算。前者提示“请先结束当前 CAD 命令”，后者立即显示“图纸内容已变化，请重新核对”，提供复制本次输入摘要的能力。最终提交仍做原检查，不自动重放旧编辑。结合[桌面测试清单](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/docs/FILL-REVIEW-MODELESS.md?plain=1#L16)验证平移缩放、切图、修改实体、撤销、换台账、关闭原图。取消和提交失败分别记账。

<a id="r18"></a>
### 18　命令可发现性和快捷操作

优先利用已有 Ribbon、U1HELP 和命令行，减少用户在图面和帮助之间来回切换。

| 场景 | 当前容易产生的理解 | 建议显示在决策点的文字或动作 |
|---|---|---|
| U1F、U1U、U1S | [Ribbon](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/UI/RibbonDefinition.cs#L57)用“生成 / 更新 / 提交”，[U1F 帮助](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Infra/CommandHelpCatalog.cs#L50)未强调重定义 | “U1F 新建 / 重定义”“U1U 沿用记录更新”“U1S 只提交 BOQ”。U1F 已有重定义角标，终审再显示将清除哪些旧信息及是否吸收预留标记，主按钮写具体机台与动作。保持 [D-052](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L1717) |
| U1LX 逐段输入 | [提示](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Unl/QuickLineFeature.cs#L138)统一写回车保留，无标段实际取几何长度 | 有标时写“回车保留 3000 mm”，无标时写“回车按图长 3000 mm 新建”。首段说明“Esc 结束，已填写段保留” |
| U1UL 旧图归位 | [帮助](https://github.com/sumce/UNCAD/blob/7ebf66507d63e2a61e58c38727f562501ba70f0f/src/UNCAD/Infra/CommandHelpCatalog.cs#L36)写位置匹配旧标不动，与[已接受修订](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L333)不一致 | “旧标可选相邻线段或图框，符合位置条件的旧标也会归位，不补写关联。”仅在未命中时展开距离、角度条件。保持原侧和沿线位置 |
| Xauto 重排 | [确认前已有部分诊断](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/XAuto/XAutoFeature.cs#L147)，[只提示条数](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/XAuto/XAutoFeature.cs#L207) | 先列最多 3 条已知会影响图面的提示，附对象句柄及“查看全部”。执行中才发现的情况继续在结果页列出 |
| U1B 软管 | 取点及标注阶段的取消效果不同，[省略标注仍可提交轮廓](https://github.com/sumce/UNCAD/blob/2729206764936d40bbe8c2ea498cfc42ad17b4d0/src/UNCAD/Features/Hose/HoseFeature.cs#L87) | 区分“结束取点”“跳过标注，保留软管”和“撤销整次绘制”。标注前明示[默认文字长度 1500 mm](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/DECISIONS.md?plain=1#L2115)，避免当成实测统计。具体 Esc 行为再做宿主键盘测试 |

**高频操作建议**　沿用 PDF 已有 Ctrl+F 和空格切换的习惯。搜索框 Enter 刷新或进入列表，编辑格 Enter 完成当前项，Esc 优先退出当前编辑。执行写入依靠明确的主操作。建议先验证输入法候选、数字小键盘、焦点回到 CAD、连续处理多个图框四类场景，再决定跨窗口快捷键，避免抢占 AutoCAD 命令。

## 五、优先减少哪些操作

**先把跨窗口的重复判断变成一次可见的选择。** 下表比较同一个任务的最短操作路径。点击数按现有按钮逻辑估算，排除打开窗口、输入筛选词和最终确认，不代表现场计时。

| 用户要完成的事 | 当前路径 | 改进后的路径 |
|---|---|---|
| PDF 在 7 个已选有效框里只出筛中的 2 框 | 取消全选，再勾回两行，最少 3 次切换 | 点一次“仅选当前 2 框”，立即显示已取消筛选外 5 框，允许撤销 |
| 已输入统一值 100，保留另一个 80 mm 建议 | 分别改两个零值，或全填后再手动恢复 80 | 点“只填零值 2 框”，80 保留，撤销仅回退本次批量动作 |
| 纠正第 42 行错误 | 看行号，滚动查找，选格，重新输入 | 确认失败后光标直接在错误格，输入即可 |
| 交付前查低预留 | 翻看每台截断备注，回图按回路寻找 | 点“待核对 3 框”，显示逐框行，双击定位或复制问题清单 |
| 再次处理已有图框 | 在“生成 / 更新 / 提交”间辨认，选错后退出 | 命令入口直接标明“重定义 / 沿用记录 / 只提交 BOQ”，提供适用任务示例 |

**界面层次建议**　保持现有风格，先统一以下三个位置。标题说任务和对象，例如“更新清单 · M002 / 主电源 / DP-02”。表格之上只保留影响当前列表的检索和选择操作。底部左侧说明本次会改变什么，右侧按钮写“更新 3 框”“导出 2 份 DWG”等具体动作。灰色表示主动未选，黄色标识可继续但需关注，红色只提示无效或失败。三类均显示状态文字。长路径、诊断代码和操作细节按需展开并可复制。

## 六、落地顺序与验收

**建议拆成四批，每批能独立验证。** 小改动可以与较大改动分开交付。

| 批次 | 范围 | 完成判据 |
|---|---|---|
| 先保护图面与选择 | 01–05、07 | 同一趟任一入口一致，锁层不重标，输入和提交身份一致，快速全选无额外成员，完整机台不丢失，拒绝 NaN |
| 再保护批量结果 | 08–10、13、15 | 逐框提醒可回查，清空有明确确认，无文件任务不碰输出目录，文件状态与报告、重试建议一致 |
| 并行做可用性与性能 | 06、11、12 | 小屏可看到并编辑数据，暗色能辨认机台，千框查询达成约定目标且命中集合相同 |
| 收敛跨窗口操作 | 14、16–18 | 下一步与用户可执行动作一致，区分已保存及临时状态，失效计划不提交，快捷键行为可预测 |

**建议保留的设计**　现有非模态评审、按身份处理同名回路、文件占用预检、按机台归档、结果复制及 PDF 文件级发布保护都有直接价值。高风险动作显示范围和后果，普通成功路径不增加额外确认。结果和异常字段由 Core / Features 提供结构化数据，Cad 负责对象与事务，UI 只呈现和编辑传入模型，Infra 负责刷新及日志。沿用[分层约定](../ARCHITECTURE.md)和[已知范围](../KNOWN-ISSUES.md)。

### 建议的现场走查

以下是待执行的任务测试，没有假定真实用户已经完成，也不以主观评分代替观测。找初次使用者和熟练制图员各自独立走一轮，在相同样例上记录完成时间、误选、回退次数和是否需要求助。

| 任务 | 观测点 | 通过条件 |
|---|---|---|
| 同机台两条“主电源”，改选另一台后再切回 | 观察何时核实上游以及改 ID 后的默认行为 | 进入评审的机台、回路、上游均正确 |
| 125% 和 150% 下核对 3 条未匹配项，改第 42 行预留 | 记录是否需移动窗口、逐屏滚动找错误 | 每行均可达，错误一次定位，保留 0 后能回查 |
| 混合选择完整、缺项、待确认机台，分别运行 U1U、U1S、U1DWG | 用户在确认前说出会写哪些图、哪些文件 | 预测与实际一致，主动取消无写入 |
| 多页 PDF 中只改出某一台，保留另两台 | 用户先说出涉及的文件名和页数 | 无误覆盖，故意未选无需修复，失败保留旧文件 |
| 在评审时缩放、切图、改实体，模拟 BOQ 目录不可用 | 是否能判断图纸是否已提交、下一步如何恢复 | 没有过期写入，不要求用户盲目重跑已提交的步骤 |

### 本轮验证记录

| 验证项 | 结果与边界 |
|---|---|
| 定向测试 | UI 回归、PDF 评审、结果页、预留、XSTS、评审会话、设置等 7 类，65 / 65 通过 |
| 全解决方案 | `dotnet test UNCAD.slnx --no-restore`，2449 通过、0 失败、0 跳过，约 5 分 8 秒。定向测试与全量有重叠，不相加 |
| 仓库性能基准 | `./scripts/benchmark.ps1 -XLayoutFrames 100,1000,5000 -Repeats 3`，7 项性能测试及 10 次 Core Console 执行退出码均为 0。含 DWG、PDF 自检及排版几何检查。36 框冷态收集与统计 252 ms，预算 30000 ms，只覆盖该阶段 |
| 附加临时图实验 | 隔离运行 AutoCAD 2022，使用项目模板的副本。8 组整趟重做、4 组逐段标注、1 组空清单写表。调用产品选择或扫描、写入和重读路径，未驱动桌面 Ribbon |
| 窗口及性能实验 | Windows 11、i7-12700H、15.7 GB、.NET Framework 4.8。真实 WPF 离屏渲染，合成数据来自[界面样例](../../tests/UNCAD.Tests/UiScreenshotGalleryTests.cs)和额外边界样例。图中机台、路径及交付状态为样例，13 张原始截图均未使用客户资料 |
| 尚未覆盖 | AutoCAD 交互桌面的真实多屏切换、中文输入法和读屏软件、WebView2 成功覆盖 WPF 的交接、真实网络并发与文件回滚故障。预览布局只走 WPF 兜底。未执行发布、安装或修改客户图纸 |

现有测试通过说明其覆盖范围内的断言成立。建议针对每个确认的问题先加入能复现该场景的测试，再改行为。特别补充“从有效选择变为无效”“快速连续操作”“某条输入错误但已滚出视野”“图纸成功而文件失败”等状态变化。检查表内实际行、返回集合、提交后重读及用户得到的下一步，不能仅以窗口能打开或函数返回成功为准。
