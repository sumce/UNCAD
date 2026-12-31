# UNCAD Pro 操作体验修复与复测

本轮以 [原评审](PRODUCT-UX-REVIEW-2026-12-20.md) 的 `7ebf665` 为基线，沿用原文的 01–18 编号。开发版本、已发布包和安装状态见[3.10.1.1 准备记录](https://github.com/sumce/UNCAD/blob/9959dc849e73c282e04353e61664d1c1ff9b23a7/docs/PROJECT_CONTEXT.md#status)。图纸测试使用 AutoCAD 2022 Core Console、随项目提供的模板副本和临时实体。窗口截图使用实际 WPF 控件与合成样本。

**复测结论**　12 项 P1 和 6 项 P2 均已修复。Debug 和 Release 各通过 2,615 项测试，另有 26 项 AutoCAD 功能自检通过。千框窗口通配筛选同步耗时中位数从 4,088.72 ms 降至 4.02 ms。大批量排版仍需等待图元移动和事务提交，万框单次冷态约 26.4 秒。完整桌面交互的复核范围见文末。

## 操作变化

### 绘图、选机台与排版

| 编号 | 现在的行为 | 回归证据 |
|---|---|---|
| [01](PRODUCT-UX-REVIEW-2026-12-20.md#r01) | U1Q、U1C 重选任意一段或偏移线时，先按同类标注的归属记录恢复整趟。成员缺失、冲突或无法完整替换时保留旧输出。同色、同位置的手绘线也保留。 | [整趟替换、锁层和重叠原线](../../tests/UNCAD.CadIntegration/DrawingWriteRegression.cs) · [Xauto 换线](../../tests/UNCAD.CadIntegration/XAutoParallelReplacementRegression.cs) |
| [02](PRODUCT-UX-REVIEW-2026-12-20.md#r02) | U1LX 仅在原段没有标注时新建。旧标写入失败时说明图层、句柄和处理方法，该段不计成功。按回车保留动态尺寸，显式输入仍可改值。 | [原生尺寸](../../tests/UNCAD.CadIntegration/QuickLineDimensionRegression.cs) · [命令路径](../../tests/UNCAD.Tests/QuickLineFeatureContractTests.cs) |
| [03](PRODUCT-UX-REVIEW-2026-12-20.md#r03) | 机台 ID 改变后，失效的回路和预览立即清空。按钮、回车和双击确认前都复核身份。保留等价 ID 的识别。 | [切换和键盘操作](../../tests/UNCAD.Tests/MachinePickerWindowTests.cs) · [无效输入](../assets/ux-fixes-20261220/picker-staleM999.png) |
| [04](PRODUCT-UX-REVIEW-2026-12-20.md#r04) | XLAYOUT 批量勾选前先应用输入的筛选，仅处理当下可见行，保留原有隐藏勾选。已选和未选视图随后刷新。中英文引号可包住空格，数字区间按边界匹配。 | [快速点击和状态筛选](../../tests/UNCAD.Tests/XLayoutSelectionWindowTests.cs) · [筛选语法](../../tests/UNCAD.Tests/XLayoutSelectionFilterTests.cs) |
| [05](PRODUCT-UX-REVIEW-2026-12-20.md#r05) | U1DWG 确认时固定包含核验通过项。执行时再次合并通过项与强制项。取消整批不写文件。结果保留跳过的机台及原因。 | [选择和范围](../../tests/UNCAD.Tests/DwgExportSelectionWindowTests.cs) · [混合批](../assets/ux-fixes-20261220/dwg-after-150.png) |

**现场复现对照**　用 3000 mm 和 2000 mm 两条原线做一趟，分别重选输出、原线 A、原线 B、原线 A+B。U1Q 和 U1C 共 8 组，均保留两条原线及两段覆盖。U1Q 标注为 5000 mm，U1C 沿用规定的 2000 mm 占位值。另用 2400 mm 重写一条旧标为 3000 mm 的线，显式关联和位置匹配的锁层场景均只留下原来的 3000 mm。

### 清单评审与写入

| 编号 | 现在的行为 | 回归证据 |
|---|---|---|
| [06](PRODUCT-UX-REVIEW-2026-12-20.md#r06) | 窄屏或低高度时优先显示清单，可切换线路预览并保留输入。并排预览时也按右栏尺寸调整工具栏。批量表折叠的列仍能在选中行详情中核对。 | [实际控件高度、第三行可见性与预览切换](../../tests/UNCAD.Tests/CompactReviewTests.cs) |
| [07](PRODUCT-UX-REVIEW-2026-12-20.md#r07) | 单框和批量均拒绝非有限值、负数和超过 100000 mm 的输入。单格空白按 0，统一值为空不覆盖。可只填零值并撤销。错误定位到具体行和输入格。 | [批量录入](../../tests/UNCAD.Tests/DeviceReserveWindowTests.cs) · [第 42 行定位](../assets/ux-fixes-20261220/badcell-confirm.png) |
| [08](PRODUCT-UX-REVIEW-2026-12-20.md#r08) | 文件是否生成与预留提醒分别统计。逐框提醒可按机台、回路、上游和句柄筛选、复制，双击一行或点“定位图框”可平移视图。0 和不足 100 mm 的值仍允许确认，不会自动补齐。 | [结果与筛选](../../tests/UNCAD.Tests/BatchUpdateResultWindowTests.cs) · [逐框明细](../assets/ux-fixes-20261220/attention-detail.png) |
| [09](PRODUCT-UX-REVIEW-2026-12-20.md#r09) | 空计划会清空原有数据时，终审列出受影响图框和行数，默认不允许提交，需单独勾选。可只看将清空的框，提交仍作用于整批。原本空表不增加确认。 | [清除范围与确认](../../tests/UNCAD.Tests/BatchFillConfirmationWindowTests.cs) · [终审界面](../assets/ux-fixes-20261220/clear-150.png) |
| [10](PRODUCT-UX-REVIEW-2026-12-20.md#r10) | 无 BOQ 任务时跳过目录与文件预检。图纸写入失败整批回滚。若图纸已提交而文件输出失败，单独报告文件状态、还原情况及补救步骤。 | [任务和恢复建议](../../tests/UNCAD.Tests/FillBoqOutputStageTests.cs) · [写入保护](../../tests/UNCAD.Tests/OutputSafetyContractTests.cs) |

**文件失败后**　还原不完整时先核对受影响文件与备份。完整机台可重跑 U1S，缺回路机台先扩大选集或补齐回路。确实要出部分清单时，用 U1U 再次显式确认。同步空清单也要重跑 U1U 核对清空范围。

### 检索、出图与异常恢复

| 编号 | 现在的行为 | 回归证据 |
|---|---|---|
| [11](PRODUCT-UX-REVIEW-2026-12-20.md#r11) | XLAYOUT 复用机台分组和上游判定，每次搜索只解析一次条件。XSTS 复用表格检索数据。 | [千框和五千框查询](../../tests/UNCAD.Tests/XLayoutSelectionWindowTests.cs) · [XSTS 表格操作](../../tests/UNCAD.Tests/XstsWorkbenchInteractionTests.cs) |
| [12](PRODUCT-UX-REVIEW-2026-12-20.md#r12) | 排版树使用主题前景色。搜索和勾选控件提供辅助名称，树节点提供可读取的勾选状态。 | [控件测试](../../tests/UNCAD.Tests/XLayoutSelectionWindowTests.cs) · [深色树](../assets/ux-fixes-20261220/layout-dark-150.png) |
| [13](PRODUCT-UX-REVIEW-2026-12-20.md#r13) | PDF 区分可见、筛选外已选、输出页数和文件数。“仅选当前”可撤销。主动未选项使用中性状态，页序与表格排序分离。 | [选择和页序](../../tests/UNCAD.Tests/PdfExportReviewWindowTests.cs) · [文件计划](../../tests/UNCAD.Tests/PdfOutputPlanTests.cs) |
| [14](PRODUCT-UX-REVIEW-2026-12-20.md#r14) | XSTS 分开显示已选、应有、缺少和待确认。缺基准先核实台账，同名歧义先定位具体图框，缺项先补选，重复框单列提醒。命令行及日志也分开列出实际已确认数量。 | [同名与选集指引](../../tests/UNCAD.Tests/XstsGuidanceTests.cs) · [命令、文件与记录](../../tests/UNCAD.Tests/XstsGuidanceOperationTests.cs) · [待确认示例](../assets/ux-fixes-20261220/pending-150.png) |
| [15](PRODUCT-UX-REVIEW-2026-12-20.md#r15) | 操作记录区分取消、失败、部分完成和成功。机台、已确认回路及待确认图框分开计数。异步刷新和非模态评审在实际结束时记账。 | [操作记录](../../tests/UNCAD.Tests/OperationLogTests.cs) · [批量提前退出](../../tests/UNCAD.Tests/BatchFillUpdateContractTests.cs) · [排版参与范围](../../tests/UNCAD.Tests/XLayoutOperationTests.cs) |
| [16](PRODUCT-UX-REVIEW-2026-12-20.md#r16) | 日志搜索和已还原设置不再触发未保存提示。U1SET 的“保存来源并刷新”只保存来源，与 U1DATA 共用同源任务。换源、关窗和其他 CAD 实例更新快照后，按当前来源重新核对状态。 | [窗口交互](../../tests/UNCAD.Tests/SettingsRefreshInteractionTests.cs) · [任务合并和失败回退](../../tests/UNCAD.Tests/MachineDataRefreshCoordinatorTests.cs) |
| [17](PRODUCT-UX-REVIEW-2026-12-20.md#r17) | 提交前显示不可提交的具体原因。临时阻塞可恢复，已失效计划不能重新放行。可复制当前输入再重跑。最终写入前仍检查来源及授权。 | [状态测试](../../tests/UNCAD.Tests/FillReviewSessionStateTests.cs) · [失效窗口](../assets/ux-fixes-20261220/invalid-150.png) · [桌面走查](../FILL-REVIEW-MODELESS.md) |
| [18](PRODUCT-UX-REVIEW-2026-12-20.md#r18) | Ribbon、U1HELP 和命令提示在操作前说明重定义、沿用记录、只提交 BOQ、标注默认值及取消后果。Xauto 可查看全部已知提醒，U1UL 说明位置匹配边界。 | [命令提示与范围](../../tests/UNCAD.Tests/DrawingCommandGuidanceTests.cs) |

**台账边界**　显式刷新保留原有导入规则。读取失败时保留旧快照。格式有效但导入 0 条回路的工作簿仍可能形成空快照，界面会提示“无可用数据”，需要核对机台 ID、回路名称与删除线。打开设置和执行绘图命令均不会发起下载。

## 界面与操作复测

沿用[原评审的小屏样本](PRODUCT-UX-REVIEW-2026-12-20.md#r06)，按照 1366 × 768 屏幕扣除 40 物理像素任务栏，分别换算成三种缩放下的工作区。表中为真实 WPF 窗口在对应尺寸约束下的控件高度，单位为逻辑像素（DIP），箭头左侧为修复前，右侧为修复后。样本内容相同。紧凑模式下清单优先显示，三维预览通过按钮切换。浅色、深色分别对照 U1F、U1U、预留、PDF、排版和统计窗口，三档下的对应尺寸均一致。

| 核对区域 | 100% | 125% | 150% |
|---|---:|---:|---:|
| U1F 清单，3 项未匹配 | 255 → 255 | 49 → 270 | 0 → 181 |
| U1U 清单，3 项未匹配及图层提示 | 111 → 281 | 0 → 254 | 0 → 165 |
| U1U 清单，已匹配、有零预留提示 | 225 → 297 | 91 → 263 | 1 → 174 |
| PDF 图框列表 | 292 → 292 | 158 → 256 | 69 → 167 |
| XLAYOUT 机台树 | 277 → 281 | 143 → 261 | 54 → 171 |
| XSTS 机台表 | 205 → 205 | 75 → 244 | 75 → 155 |

![150% 等效工作区下，U1U 可同时查看三行清单及确认按钮](../assets/ux-fixes-20261220/update-150.png)

- **预留与确认区**　20 个零值样本的预留窗口从三档均高 711 DIP 变为 640、535、446 DIP。150% 样本的确认按钮位于 y=408–440。48 行样本在第 42 行输入错误，点确认后该行滚入视野，编辑器取得焦点。单框和批量均拒绝 `NaN`、−1、100001。留空、0、80、100 mm 分别得到 29.4、29.4、29.48、29.5 m，同一输入下两个入口的数量一致。
- **机台和排版**　先选 M001，再输入 M999、空串或 M00，均无旧回路可提交。输入有效的 M002 后返回 M002。XLAYOUT 输入 `M-3F-07` 后立即全选、等待刷新后全选均为 2 条。原有 5 条未选项全部勾选后，“仅未选”变为 0 条。中英文双引号包住 `AC Rack 2-1` 均命中 1 条。
- **出图范围**　U1DWG 完整机台 M001 始终包含在确认集合中，强制勾选 M002 后为两台。PDF 按机台出图时，[筛选后](../assets/ux-fixes-20261220/pdf-filter-150.png)可见 2 框，筛选外已选 5 框，计划 7 页、3 份。点[仅选当前](../assets/ux-fixes-20261220/pdf-only-150.png)后为 2 页、1 份，撤销恢复 7 页、3 份。比例输入 0 时无法导出。
- **辨识与辅助操作**　暗色树主文字由黑色改为白色，背景 `#292929`，按相对亮度计算对比度由 1.44∶1 提高到 14.55∶1。通过 WPF 自动化接口检查搜索框、树节点、复选框和统一值输入的名称与勾选状态。实际读屏软件仍需桌面走查。
- **双渲染器**　在本机 WebView2 运行时使用本地页面。单框与批量的并排、切换模式均绘制出样本的 5 段线路。切换批量行后仍显示 5 段，单框切回清单保留手填的 1234 mm。另让单框查找不存在的页面，内置 WPF 仍显示 5 段并提示缺失原因。

### 图纸与文件边界

在临时图中，旧表含表头和两行各六格的数据。[写表回归](../../tests/UNCAD.CadIntegration/TableFillSelfTestCommand.cs)先分别检查清除 1 行、2 行和范围外的计数，确认预检没有写表。清除范围设为第 1 个数据行且计划为空，提交后重读，仅该行六格清空，第二行、表头、行高和列宽均未改变。批量窗口另测混合计划、默认禁止提交、单独确认和只看待清空图框。

**逐框回查**　同一机台 3 张图框，2 张为 0 mm、1 张为 80 mm，已生成 1 份 BOQ。异常筛选保留这台机台，明细按图框显示 3 条。选中上游为 DP-02 的行，回调收到 AB2。另在 [AutoCAD 定位回归](../../tests/UNCAD.CadIntegration/ReserveLocateSelfTestCommand.cs)中构造两张同名、不同上游的图框，先定位第二张再定位第一张。两次视图中心误差均为 0，缩放和旋转不变，空句柄、未知和已删除图框均不触发定位。

**统计与文件**　XSTS 混合样本的 6 张图框中，有同名不同上游、重复框、缺上游的同名项、可唯一配对项及额外项。报告显示已选 4、应有 5、已确认 3、待确认 1 框，操作记录单列待确认句柄 A4。锁定已存在的报告文件后尝试写入，旧内容保留，操作标记失败，本次输出文件数为 0。

**跨进程台账**　在独立临时目录生成本地 XLSX 和 SQLite，读写进程共用同一数据库。另一进程将 2 条回路换为 37 条同名、不同上游的回路，重新读取后 37 个上游均保留。旧评审仍保留原来的两条输入，写入前的版本校验拒绝旧快照。随后导入损坏的 XLSX，原 37 条仍可读。换为有效空表时显示“无可用数据”，另一进程移除快照后也没有沿用旧状态。这里验证了跨进程读写与重读，未连接外部服务器。

### 集成测试中另外发现的两处问题

两项均用改动前的版本复现，修正后在 AutoCAD 2022 中重跑通过。

- [局部扫描](../../tests/UNCAD.CadIntegration/ScopedScanSelfTestCommand.cs)与全图扫描曾对同一标签给出不同结果。现在保留关联文字的原有顺序，线性尺寸的文字被移到图框外时也检查两侧界线原点。临时图另加 3,000 条范围外线路，框内 3 段的归属和数值与全图扫描一致。
- [软管块族自检](../../tests/UNCAD.CadIntegration/RuanguanBlockFamilySelfTestCommand.cs)原先把两个不同的 2 m 软管块合计期望写成了 2 m。现逐个验证各为 2 m，两块合计为 4 m，再次选中同一实体仍为 4 m。只修正了测试断言，软管统计规则保持不变。

## 检索性能与结果核对

取 50 个机台、1,000 条回路，将评审基线和新代码的匹配结果按原始行逐个比较。21 个输入覆盖空词、机台、回路、上游、大小写、区间、通配、包含及排除，分别运行智能组合、满足全部和满足任一三种模式。共 63,000 次对照，没有差异。另按新规则验证带空格的精确词和数字区间边界，这两种原有错误不要求复现旧结果。

### 窗口计时

用[原评审](PRODUCT-UX-REVIEW-2026-12-20.md#r11)相同的机器、Debug 配置和窗口样本，预热 1 轮再交替测 5 轮。下表列出同步耗时中位数。XLAYOUT 采用 50 台、1,000 框的智能组合，XSTS 切换机台查询词并保留 8 组材料列。

| 操作 | 命中数 | 修复前 | 修复后 |
|---|---:|---:|---:|
| XLAYOUT 机台 `M001` | 20 | 34.14 ms | 12.51 ms |
| XLAYOUT 回路 `C0001` | 1 | 33.29 ms | 11.14 ms |
| XLAYOUT 通配 `C00*` | 99 | 4,088.72 ms | **4.02 ms** |
| XLAYOUT 清空关键词 | 1,000 | 38.39 ms | 16.60 ms |
| XSTS 1,000 框搜索 | 20 | 46.77 ms | 4.36 ms |
| XSTS 5,000 框搜索 | 100 | 124.63 ms | 6.42 ms |

[自动化测试](../../tests/UNCAD.Tests/XLayoutSelectionWindowTests.cs)在已经打开的窗口中筛选 `C00*`，两种规模均命中 99 条。1,000 框的同步耗时中位数为 Debug 2.85 ms、Release 2.79 ms，5,000 框分别为 10.43 ms、8.33 ms。同步耗时包括匹配和重建树，未计输入延时和后续绘制。

### 连续输入到离屏绘制

另在 Release 的真实窗口里加入 A、B 两个区域。依次将输入框内容改为 `C`、`C0`、`C00`、`C00*`，相邻输入间隔约 20 ms。以最后一次输入为起点，等待 150 ms 延时筛选和界面队列处理，结果稳定为 99 条后用 WPF 绘制位图。预热后取 5 轮中位数。该时间包含排队与离屏绘制开销，不能据此推算物理显示器的响应时间。

| 图框数 | 结果更新 | 离屏绘制完成 | 5 轮绘制完成时间范围 |
|---:|---:|---:|---:|
| 1,000 | 255.73 ms | 265.60 ms | 255.20–312.85 ms |
| 5,000 | 244.80 ms | 258.49 ms | 245.49–271.23 ms |

两组耗时范围重叠。5,000 框下，单独筛选上游 `UP0003` 命中 1 条，`C00* !M001` 命中 97 条，切到区域 A 显示 2,500 条，恢复全部显示 5,000 条。对应同步耗时中位数分别为 9.38、7.19、18.18、19.33 ms。

### AutoCAD 分阶段基准

运行 [benchmark.ps1](../../scripts/benchmark.ps1) 的默认四档规模，设置 `-Repeats 3`。7 项纯计算基准均通过，11 次 Core Console 调用均正常完成，包含 1 次只观察、不作通过判定的探针。36 框、3,600 条线的冷态采集与统计合计 160 ms，低于仓库 30,000 ms 的预算。此预算只覆盖该项采集与统计。

[XLAYOUT 基准](../../tests/UNCAD.CadIntegration/XLayoutBenchmarkCommand.cs)逐行调用 `MatchesCircuit`，使用“满足任一”，样本包含 `C0000`。窗口样本从 `C0001` 开始，使用智能组合。两边的命中数分别为 100 和 99，各自与改动前一致。下表比较同一基准的修复前后耗时，单位均为 ms。

| 图框 / 机台 | 关键词 | 命中 | 筛选中位数，前 → 后 | 全部图框平移与提交，前 → 后 |
|---:|---|---:|---:|---:|
| 100 / 10 | `C00*` | 100 | 75.58 → 0.27 | 247.81 → 393.13 |
| 1,000 / 50 | `C00*` | 100 | 7,023.06 → 10.66 | 3,863.73 → 2,154.46 |
| 5,000 / 100 | `C0001` | 1 | 129.40 → 94.26 | 20,974.70 → 11,213.99 |
| 10,000 / 100 | `C0001` | 1 | 未测 → 213.87 | 未测 → 26,387.77 |

前两档均取 3 次热态中位数，后两档筛选取 2 次热态中位数，移动与提交只测 1 次冷态。补测万框 `C00*` 时关闭写入，3 次热态中位数为 172.31 ms，命中 100 条。百框写入比基线慢，另起进程补测 12 次，耗时在 256.79–466.62 ms 之间，中位数 294.53 ms，仍高于原 3 次中位数。此次优化针对筛选，移动阶段直接平移全部图框并提交，不含选择窗口、标签和黄框绘制。写入耗时有波动，不能据此推算完整命令的提速幅度。

排版几何自检通过 14 条断言。另一次[对照探针](../../tests/UNCAD.CadIntegration/XLayoutSelfTestCommand.cs)直接移动普通采集器的结果，可观察到重叠框和跨框线跟随移动、目标重叠。实际 [XLAYOUT 命令](../../src/UNCAD/Features/XLayout/XLayoutFeature.cs)使用安全采集和碰撞预检，这条路径由下列 26 项中的 `UNCAD_XLAYOUT_SELFTEST` 单独验证。

## 自动化验证

分别执行 `dotnet test UNCAD.slnx --no-restore -c Debug` 和 `dotnet test UNCAD.slnx --no-restore -c Release`，输出 TRX。用[仓库校验脚本](../../scripts/ci-trx-gate.ps1)逐份检查通过数、跳过数和每条结果。两份记录均覆盖[测试目录](../../tests/test-tiers.json)中的 252 个类，按大小写区分后，用例名称和参数完全相同。与原评审的 2,449 项相比，净增加 166 项。

| 检查 | 通过 | 失败 | 跳过 | 范围 |
|---|---:|---:|---:|---|
| Debug 全量 | 2,615 | 0 | 0 | 约 7 分 21 秒 |
| Release 全量 | 2,615 | 0 | 0 | 约 6 分 46 秒 |
| AutoCAD 2022 Core Console 功能自检 | 26 | 0 | 0 | Release，逐项使用隔离配置和出厂模板副本 |

每套全量包含 1,909 项纯行为、265 项源码约定、419 项 Windows 文件与窗口交互、12 项 CAD 运行时、10 项集成测试。用 [ci-local](../../scripts/ci-local.ps1) 单独复跑 SourceContract 和 PureBehavior，分别通过 265/265 和 1,909/1,909。分组和定向测试与全量有重叠，不累计。Core Console 的 26 项单独计数，涵盖标注、预留定位、写表与迁移、排版、DWG、PDF、线路检查和预览等。

### 验证边界

- 通过版本一致性检查和 Git 差异检查。TRX 校验脚本自测通过，发布来源校验脚本的 109 个模拟检查通过。以上记录截至修复验收，正式发布状态见[3.10.1.1 发布与回下载记录](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/docs/PROJECT_CONTEXT.md?plain=1#L91-L112)。
- [架构检查](../../scripts/check-architecture.ps1)仍提示 3 处原有跨模块依赖。Conduit 引用了 Fill，Fill 的单框和批量入口均引用 Submit。另有 4 个文件超过 800 行的提示。测试构建中 22 个 xUnit 提示涉及旧断言的写法，按对应源码行核对均已存在。
- 测试使用合成样本、仓库脱敏数据和出厂模板副本，未触碰客户图纸或台账。实际双屏切换、中文输入法、读屏软件、实体打印机、外部网络和在线授权未做现场验证。Core Console 与离屏 WPF 各自验证宿主逻辑和窗口操作，完整桌面交互仍需按[非模态评审走查](../FILL-REVIEW-MODELESS.md)核验焦点、切图和撤销。
