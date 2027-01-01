> 2.4.x 历史说明，按原始版本顺序收录。返回[逐版索引](README.md)，现行行为查[决策与修订](../DECISIONS.md)。

<a id="v2-4-0"></a>

# Release 2.4.0

## 稳定性修复

- 强化 U1F/U1U 的 CAD 与 BOQ 回滚流程，失败时不再覆盖用户并发保存的新版工作簿。
- 电缆与桥架按编码和名称互斥分类；重复 BOQ 行按出现次数一对一匹配。
- Ruanguan、设备、上游、图框及 `frameinfo_json` 支持 Xmerge 重命名后的块名。
- 改进在线授权离线宽限、网络工作簿缓存、Ribbon 重建和发行载荷校验。

## 发布校验

- 统一版本：`2.4.0` / `2.4.0.0`。
- 使用新的版本专属 `ProductCode`，保持原 `UpgradeCode`。
- 仅生成 `UNCAD Pro` 在线授权包。
- 测试与打包命令见 `docs/RELEASE-RUNBOOK.md`。

<a id="v2-4-1"></a>

# Release 2.4.1

## 机台数据与性能

- U1SET 的“刷新”是机台工作簿唯一的解析入口；支持本地和 HTTP/HTTPS 工作簿。
- 解析后的统一 `U_` 字段和普通 `回路名称` 写入每用户 SQLite 快照，命令执行时不检查源文件时间戳、不自动联网或重新解析。
- U1F、U1U、XSTS、XLAYOUT 按需查询快照，减少重复加载整本 Excel；源文件变化在下一次手动刷新后生效。
- 刷新过程采用事务和稳定性校验，解析或写入失败时保留上一份有效快照。

## 发布校验

- 统一版本：`2.4.1` / `2.4.1.0`。
- 仅生成 `UNCAD Pro` 在线授权包；客户和到期信息继续由 `pro.key` 提供。
- SQLite 快照默认位于 `%LOCALAPPDATA%\UNCAD\cache\machine-data.db`。

<a id="v2-4-2"></a>

# Release 2.4.2

## 批量性能

- U1U、XLAYOUT、XSTS、U1S、U1DWG、Xmerge 的多图框身份读取共用一个 CAD 读取事务，
  块定义与属性默认值按事务缓存（`CadBlockDefinitionReader`），不再每个图框重复扫描同一块定义。
- 批量 U1U 的配置/统计设置只读取一次；Ruanguan 长度与既有 BOQ 电缆型号在同一读取事务内处理；
  整批预检、单事务写入与失败回滚保持不变。
- U1LX 标签匹配改为按线序字典查找，密集图纸上的扫描更快。
- 图框识别支持旧版 `frame` 块（`frame_20260812`/`frame`/`xframe`），边框支持闭合多段线表示。

## 版本更新日志

- 新增：更新到新版本后首次打开 CAD 自动弹窗显示更新内容（`VersionChangeLog` +
  `UpdateNotesForm`），已展示版本记录在用户设置 `UNC_UPDATE_NOTES_SEEN_VERSION`；
  首次安装只显示最新版本的说明。`U1A` 关于窗仍可查看完整版本信息。

## 测试基建

- `UNCAD_PERFORMANCE_SELFTEST` 基准命令在复制的临时 DWG 上运行，不再修改用户原始图纸；
  集成测试程序集不进入发行包。

## 发布校验

- 统一版本：`2.4.2` / `2.4.2.0`。
- 使用新的版本专属 `ProductCode`，保持原 `UpgradeCode`。
- 仅生成 `UNCAD Pro` 在线授权包。

<a id="v2-4-3"></a>

# Release 2.4.3

## 启动体验

- AutoCAD 界面就绪后显示全屏、无边框的本地 HTML 品牌动画。
- 窗口生命周期由 .NET 管理，从显示起 5 秒后自动关闭；HTML 不执行关闭操作。
- WebView2 不可用时显示本地原生回退界面，不阻塞 AutoCAD；可在 `U1SET` 中关闭启动动画。

## U1LX

- 修复末端线从不同端点击时，连通路线识别数量不一致的问题。
- 标注末尾为 `00mm` 时继续作为可修改占位符，重新执行 U1LX 可纠正误填值。

## 发布校验

- 统一版本：`2.4.3` / `2.4.3.0`。
- 使用新的版本专属 `ProductCode`，保持原 `UpgradeCode`。
- 仅生成 `UNCAD Pro` 在线授权包。

<a id="v2-4-4"></a>

# Release 2.4.4

## 清单与图框更新

- 修复 `U1F`、`U1U`、`U1S` 批量流程，CAD 表格和自动 BOQ 统一使用同一固定清单项目编码。
- 用户确认的替代型号、图框身份和变更历史写入 `frameinfo_json`，后续 `U1U` 会复用有效记录。
- 旧版图框与 `xframe` 继续兼容，迁移和更新保持用户现有表格尺寸不变。

## 排版与统计

- 强化 `XLAYOUT` 的图框身份读取及重复标记范围处理。
- `XSTS` 对未知机台、异常图框和多出回路给出明确统计结果。
- 改进 `Xmerge` 的同名块定义处理、批量导入和失败回滚。

## 发布校验

- 统一版本：`2.4.4` / `2.4.4.0`。
- 仅生成 `UNCAD Pro` 在线授权包；客户和到期信息继续由 `pro.key` 提供。

<a id="v2-4-5"></a>

# Release 2.4.5

## 统计识别

- `U1F`/`U1U`/`UNADD` 支持识别对齐标注/转角标注中人工输入的文字覆盖（如 `2000mm`、`桥架200*100 2500mm`）。
- 只读人工文字覆盖；自动测量（`<>` 或空覆盖）的标注不参与统计，避免几何尺寸线被误计。
- `U1SET` 统计汇总新增"尺寸标注文字 (DIMENSION)"独立开关（`UNADD_DIMENSION_ENABLED`，默认开启）。

## 标注与界面

- 新增 `U1D` 对齐标注转文字：按原位置、原角度生成可编辑单行文字，保留原尺寸线并抑制原标注文字。
- 修复 150% 及以上屏幕缩放下配置中心等窗口输入框与页面显示不全的问题；`TableLayoutPanel` 固定行列样式按 DPI 预缩放。
- U1Q/U1LX 平行线标注重跑通过元数据回溯源线段，不再重复生成；跳过原因逐项提示。
- Xmerge 合并保持块样式签名，批量导入增强。

## 发布校验

- 统一版本：`2.4.5` / `2.4.5.0`。
- 仅生成 `UNCAD Pro` 在线授权包；客户和到期信息继续由 `pro.key` 提供。

<a id="v2-4-6"></a>

# Release 2.4.6

## 标注

- `U1Q1/U1Q2/U1Q4` 和 `U1C` 的标注改为**两行 MTEXT**：第一行写固定清单「1.名称」的完整型号（如 梯形桥架200Wx100H），第二行写长度（如 2500mm）。对齐仍为中下，锚点与原单行 `DBText` 同点，位置不变。
- 规格不在固定清单里时**报错中止**，与图框写入一致（D-016）。
- 两行 MTEXT 的行距固定为 **0.75 倍字高**（原默认 1.66 倍，两行显得太散）。

## 统计识别

- 读取端按 **MTEXT 为单位**把两行配对还原成单行写法（`桥架200*100 2500mm` / `⌀20线管 2000mm`），统计引擎继续识别。
- 配对是严格的：第一行必须是固定清单里的桥架/线管型号、第二行必须是纯长度。**孤立的 `2000mm` 与老单行标注照旧按电缆统计**，老图纸一条都不漏。
- 重跑 `U1Q*`/`U1C` 时自动把作用范围内的旧单行标注替换成两行；不重跑就不动。

## 修复

- U1U 更新时，规划行与旧行仅凭名称（如都叫"电缆"）匹配时，不再继承旧行的清单编码与匹配标记——否则会把一个规格的编码盖到另一个规格上，且写出前的两道闸都会放行。
- 桥架旧格数写法（`桥架200*100 12.5格`）迁移成毫米时，若结果不以 0 结尾（如 `12.5×250=3125mm`），统计读不出。现在**不迁移**，保留旧格数写法——统计照样认，避免下一次 U1F/U1U 静默丢掉这条桥架。
- 固定清单 8.11「插座漏电相序检测仪」名字含"插座"却被当成插座行，在清单确认后被策略静默删掉。有固定编码的行现在由编码判定是否插座，不再按名字误删。

## 文档

- README 命令表把 `U1C` 从"按统一设置中的参数绘制软管"改为"按统一设置中的管径绘制线管标注（同时更新图框内 Ruanguan 软管块长度）"。

## 发布校验

- 统一版本：`2.4.6` / `2.4.6.0`。
- 仅生成 `UNCAD Pro` 在线授权包；客户和到期信息继续由 `pro.key` 提供。

<a id="v2-4-7"></a>

# Release 2.4.7

## BOQ 自动填充

- `U1SET` 新增独立“电盘”开关；电盘、断路器和插座盘分别控制。
- `I-Line盘` 按固定清单分别生成电盘与断路器，不再用同一个类别或开关代替。
- 电盘继续按固定清单类别与额定电流精确匹配，不自动猜测相邻规格。

## U1U 更新

- 长两行线管 MTEXT 改用文字插入点或对齐点归属图框，避免外包框中心落入相邻图框后漏统计。
- 有新线管测量结果时更新现有数量；无法确认测量范围时继续保留原数量。
- `Ruanguan` 动态块仍是软管自动长度的唯一来源。

## 桥架标注

- `U1F/U1U` 自动把旧桥架标注升级为固定清单 BOQ 型号加长度的两行样式。
- 迁移时保留旧标注角度，并修复已经迁移但错误变为水平的标注。

## 界面与时间

- 优化 `U1SET`、在线授权与关于窗口的 WinForms 页面、卡片和操作布局。
- 构建时间统一显示为 UTC+8。

## 发布校验

- 统一版本：`2.4.7` / `2.4.7.0`。
- 仅生成 `UNCAD Pro` 在线授权包；客户和到期信息继续由 `pro.key` 提供。

<a id="v2-4-8"></a>

# Release 2.4.8

## 桥架与标注

- 修复桥架 BOQ 两行 MTEXT 在格式码、额外空白和大小写差异下的识别与求和，长度行不再误计为电缆。
- 两行标注严格按“固定清单型号 + 纯长度”配对，孤立长度或带前缀的文本不会被误识别为桥架项目。
- 修复 `U1Q*` 在大坐标、多角度斜线下的端点、中点和偏移计算，批量标注稳定生成。

## Excel 兼容

- 统一机台表在前 51 个物理行内自动识别表头，兼容第二行表头。
- 固定清单生成脚本采用同一套表头识别规则，避免模板表头位置变化导致读取失败。

## 界面与发行包

- 修复 Windows 150%/200% 缩放及多显示器切换下窗口超出工作区、导航和列表尺寸未跟随 DPI 的问题。
- 热修：机台选择窗口改为内容与剩余空间自适应布局，修复输入框被裁切、列宽溢出和字体放大后区域重叠。
- 移除未使用的 JSON 依赖，减少宿主加载冲突并缩小发行包。

## 发布校验

- 统一版本：`2.4.8` / `2.4.8.0`。
- 仅生成 `UNCAD Pro` 在线授权包；客户和到期信息继续由 `pro.key` 提供。

<a id="v2-4-9"></a>

# UNCAD Pro 2.4.9

发布日期：2026-09-20

## 变更

- 机台 ID 与设备名称匹配统一忽略大小写、Unicode 空白及文本内部空格，兼容 `M Q-01`/`MQ-01`、`设备 A`/`设备A` 等输入差异。
- 图框、Excel 快照、XSTS、XLAYOUT、DWG 导出、U1S/自动提交和 BOQ 分组共用同一身份匹配规则。
- 匹配规范化只用于比较；原始文本仍用于显示、写回和持久化。
- 图框属性与设备块属性的机台/设备身份不一致时停止并提示，不再静默采用设备块名称。

## 验证

- 受影响专项测试：53/53 通过。
- 全量测试：793/793 通过。
- `dotnet build UNCAD.slnx --no-restore`：0 错误、0 警告。

客户、授权和有效期继续由在线 `pro.key` 提供，本版本不将客户信息写入程序集或 Bundle。

<a id="v2-4-10"></a>

# UNCAD Pro 2.4.10

Release date: 2026-09-27

## Highlights

- Added the read-only `U1L3D` WebView2/Three.js preview for U1L isometric routes. The preview uses the selected frame, cached upstream/downstream machine data, and a 4800 mm axis step.
- Fixed U1U cable over-counting caused by malformed AutoCAD dimension extents crossing unrelated frames. Text and dimension annotations now use their authored text anchors for exclusive frame ownership.
- Stabilized BOQ table writes by avoiding delayed table-regeneration toggles, clearing content-level auto-scale overrides, and applying one native minimum row height across the generated range.
- Fixed Xmerge false incompatibility failures after `MangleName` has already isolated conflicting block definitions.
- Improved adaptive WinForms layout for machine selection and review on high-DPI, small-work-area, and multi-monitor desktops.
- Included all `Web/QuickLine3D` assets in the build, bundle, installer validation, and release package.

## Validation

- Core/unit regression suite: `dotnet test UNCAD.slnx --no-restore`.
- AutoCAD 2022 BOQ table transaction self-test: `UNCAD_TABLE_FILL_SELFTEST`.
- Package integrity and required-file verification are enforced by `release.ps1`.

<a id="v2-4-11"></a>

# UNCAD Pro 2.4.11

Release date: 2026-09-27

## Fix

- Fixed the update-notes window rendering an empty body because its auto-sized entry panels were assigned zero width by WinForms layout.
- Replaced the fragile entry-panel layout with one read-only, wrapping, scrollable text surface.
- Added a regression test that creates the actual form layout and verifies the released version and first change line are visible in a non-zero-sized body.
- Repeats the 2.4.10 highlights in the 2.4.11 in-app entry because the broken 2.4.10 dialog may already have marked those notes as seen.

<a id="v2-4-12"></a>

# UNCAD Pro 2.4.12

Release date: 2026-09-28

## Conduit models

- Added `U1C20`, `U1C25`, `U1C38`, and `U1C51` for generating the corresponding fixed BOQ rigid-conduit model directly.
- Kept `U1C` as the default-specification command driven by `U1SET`.
- Limited the visible rigid-conduit choices to the BOQ models 20, 25, 38, and 51 mm while preserving the legacy 32-to-38 mm catalog alias.
- Aggregated different rigid-conduit diameters into separate BOQ rows; repeated labels are summed only within the same diameter.

## Statistics fix

- Prevented the bare length line of a conduit-like multiline MTEXT from leaking into the cable total when the complete annotation cannot be matched.
- Preserved strict catalog-model pairing, so prefixed or altered labels are not accepted as valid BOQ conduit annotations.
- Continued recognizing legacy two-line `diameter + length` conduit labels without counting their length as cable.

## Update details

- Gave every released version its own update-details page with a scrollable version list.
- Kept the startup upgrade dialog limited to unseen versions.
- Added the complete version history to the `U1A` About window.

<a id="v2-4-13"></a>

# UNCAD Pro 2.4.13

Release date: 2026-09-29

## U13D multi-frame 3D preview

- Added `U13D` for selecting multiple complete frames.
- Frames are aligned by their workbook downstream axes using 4800 mm grid spacing,
  independent of selection order.
- The read-only preview shows all U1L routes, total cable meters, bridge meters,
  and per-frame axis offsets.
- U1Q bridge geometry is associated with a route only when source metadata gives
  a unique source line. Legacy labels are shown as unassociated instead of
  being guessed.
- U13D now labels every route with its machine and circuit, and draws compact
  upstream/downstream endpoint markers without long connector lines.
- Direction markers now follow the nearest U1L endpoints beside the frame's
  device and upstream blocks; missing anchors fall back to workbook axes with
  a visible diagnostic.
- Connected U1L segments are presented as one route in labels and the route
  list; bends and junctions no longer create separate route identities.
- The grid uses numeric east/west axes and alphabetic north/south axes:
  east increases numbers and north increases letters. XYZ color coding was
  removed from the preview.
- Dense multi-frame previews now hide route labels by default when more than
  24 segments are present. The route list remains complete, and the
  `路线标签` button enables compact, collision-avoiding labels on demand.

## BOQ table height correction

- U1F/U1U no longer enlarge every BOQ Table row to match the longest description.
  Generated rows stay at 5847.8848 drawing units; overflowing text is reduced
  without truncating the description or changing column widths and headers.
- Multi-line descriptions use a compact 0.85 line-spacing factor for a denser,
  more readable BOQ table.
- AutoCAD 2022 regression coverage checks the shipped template, long descriptions,
  repeated writes, native regeneration, DWG save/reopen and impossible margins.
