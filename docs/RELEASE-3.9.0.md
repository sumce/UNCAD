# UNCAD Pro 3.9.0

发布日期：2026-12-08

## 新增

- **`U1BP` 批量打印**（D-062）：把 LA 批量打印（<https://github.com/Edwardhehe/batchPrintZWCAD>，
  MIT，v1.15.14）内嵌进 UNCAD，清单面板新增「U1BP 批量打印」按钮。
  - 图框信息库：新增/编辑/导入导出图框，图名/图号/图幅/比例识别，动态块按“块名+可见性”区分；
  - 批量打印：扫描当前图、框选扫描、多文件跨文件批打；矩形框通用批量打印；单张打印；
  - 多格式输出：PDF / PNG / JPG / DWF / 按图框拆 DWG；PDF 合并、文件名规则、重名处理、
    图纸目录、清单编辑、行级打印样式、图号图名标红、排序；
  - 随包 PIA2/PIA3 绘图仪模板，首次加载自动安装到当前 CAD 的 Plotters 目录；
  - 图框库、签章库、三点库、设置与日志沿用 LA 原有位置（`%AppData%\AcadBatchPlot`），
    暂未并入 `U1SET`。

## 集成口径

- `U1BP` 是 UNCAD 唯一公开入口，走 UNCAD 在线授权；LA 原有的 `ZBP_*` 兼容命令保留可用，
  但不在 UNCAD 帮助/审计/`CommandIds` 公开命令表内，并且同样受在线授权约束。
- LA 自带的「安装自动加载 / 安装 Ribbon / 卸载自动加载」在 UNCAD 内自动跳过：
  安装包与 Ribbon 由 UNCAD 统一管理；菜单与 PGP 快捷键写入不再执行。
- 独立运行 LA 插件时行为不变（UNCAD 宿主检测不到时一切照旧）。

## 包体与许可

- 安装包新增 `UNCAD.BatchPlot.dll`、`PianNoCN.dll`、Newtonsoft.Json、PDFsharp、QRCoder、
  Docnet.Core、`pdfium.dll` 与 `Plotters\` 模板，压缩包约增大 4 MB（`pdfium.dll` 未压缩 4.7 MB）。
- MIT 许可声明随包：`LICENSE-LA-BatchPlot.txt`；上游来源、vendored 范围与本地改动清单见
  `vendor/la-batchplot/README.md`。上游代码保持接近 tag，便于后续合并。

## 验证

- `dotnet test UNCAD.slnx`：2,039/2,039 通过（含新增 `BatchPlotIntegrationContractTests`）。
- `release.ps1 -NoRestore`：构建 + Bundle SHA-256 + Release 全量测试 + `UNCAD_PERF_SMOKE` +
  `UNCAD_MIGRATION_SELFTEST` + `installer.ps1 -Mode VerifyPackage` 全绿（49 个包文件 SHA-256 一致）。
- 本地安装包：`UNCAD-Pro-v3.9.0.0.zip`，10,449,337 字节，SHA-256
  `FCC00D136DD61570B2BB33D71734F4DD6942167A3A99086BDE7BA6A1A1067AFD`。
- GitHub Release `v3.9.0`（Latest）：CI 资产同名 10,449,296 字节，SHA-256
  `C489EFAA13E339C017B64DCA622ECEBA7E088DB2E4C2DD4F84FA736E22C06DF5`（CI 用 Autodesk NuGet
  引用程序集打包，故与本地门禁包哈希不同，属预期）。
- 官网 `uncad.aosa.me` 已发布 `3.9.0.0`（Latest，下载地址 `/api/releases/3.9.0.0/download`），
  匿名下载 10,449,337 字节、SHA-256 与本地包一致。
- 真机需确认：AutoCAD 2022 加载 bundle 后 `U1BP` 能打开批量打印面板，图框库识别、矩形框批打、
  单张打印与 PDF/PNG 输出走通；未登录时 `ZBP_*` 应被在线授权拦截。

## 3.9.0.1 补丁（2026-12-12）

修复 Issue #1 审计中剩余的 5 项缺陷（BUG-002 / BUG-003 / BUG-004 / BUG-005 / BUG-007）：

- **U1PDF 安全发布**：先输出到同目录唯一临时 PDF，校验文件头 / `%%EOF` / 大小通过后才
  替换正式文件；打印失败或异常只清理本次临时文件，不再删除此前有效的 PDF。
- **稳定文件名**：非法字符替换、名称截断、回路与上游分隔符歧义时附稳定的 96-bit 身份
  摘要；同批同名冲突后缀由 `-2` 改为 `~dup-2`。普通短名称不变，旧 PDF 不迁移、不删除。
- **统一输出路径校验**：机台目录与 PDF 文件名统一走 `OutputLayout`（拒绝 `.`、`..`、
  Windows 保留设备名、绝对 / 驱动器路径与尾点），BOQ / DWG / PDF 共用同一规则。
- **结果窗完整性**：U1PDF 预检跳过的图框保留原因与图框句柄，结果窗区分已出图 / 失败 /
  跳过并保持总数一致；文件被占用整批中止时同样列出跳过原因。
- **BOQ 并发与回滚**：首次创建使用禁止覆盖的发布操作，已有文件只走原子替换；写后校验
  失败通过临时文件原子恢复，实际被替换的外部版本保留并报告路径；批次备份失败释放锁，
  恢复被阻塞时保留原快照。

验证：`release.ps1 -NoRestore` 全绿（Release 测试 2,070/2,070、`UNCAD_PERF_SMOKE`、
`UNCAD_MIGRATION_SELFTEST`、`VerifyPackage` 49 个包文件 SHA-256 一致）；本地包
`UNCAD-Pro-v3.9.0.1.zip`，10,450,879 字节，SHA-256
`B55D2CFCBAC53B52127753092FB937BC4834113DCDE20A218FD6C1ECE6AA8FD2`。

真机待验收：U1PDF 实际出图（打印驱动需接受同目录临时文件名）、UNC/SMB 输出目录上的
原子替换、BOQ 双进程 / Excel 外部编辑并发。

## 3.9.0.2 补丁（累计修复、工具链与开屏重构，候选）

本补丁累计未单独发布的 3.9.0.1，以及 Issue #1/#10 修复、D-063、构建/CI/依赖治理和
开屏重构。

- 机台回路查询按统一身份规则包含所有空白/大小写别名；恢复领线长度参考字段；台账快照
  短读事务、代际复核与写前固定本次数据（#11）。
- 代码规模从硬门禁调整为健康度提醒，依赖违规仍受原有门禁保护（#9）。
- 统一 UNCAD 与 UNCAD.BatchPlot 的四段版本：`src/UNCAD.Version.props` 作为单一事实源，
  `Bump-Version.ps1` 支持 Verify/WhatIf、事务式推进与失败恢复，`release.ps1` 校验两个
  实际打包 DLL 的 AssemblyVersion/FileVersion（#24）。
- 集中 AutoCAD 编译引用与构建默认值，新增 `global.json` SDK 策略与依赖清单，并修复
  WPF 临时工程 `*_wpftmp` 未继承语言版本导致的 hosted 构建失败（#25）。
- 收敛 XSTS/XLAYOUT Excel 写入与样式（#27）、修复 BOQ 列冲突与 U1S 台账固定（#17）、
  统一 U1U/U1DWG/U1PDF 结果页输出导航（#30）。
- 开屏改为原生 WPF 图纸辅助线动画：普通模式 2.4 秒关闭（1.5 秒定格），尊重 Windows
  减少动画设置（0.9 秒）；保留 U1SET 开关、点击/按键跳过、Core Console 禁用、显示器
  像素覆盖与更新日志顺序，仍为原生单路径，不引入浏览器。

验证（2026-12-14，本机 Windows + AutoCAD 2022）：`release.ps1 -NoRestore` 全绿 —— Release
测试 2,121/2,121、`UNCAD_PERF_SMOKE`、`UNCAD_MIGRATION_SELFTEST`、`VerifyPackage` 49 个
包文件 SHA-256 一致；本地包 `artifacts/Pro/UNCAD-Pro-v3.9.0.2.zip`，10,451,783 字节，
SHA-256 `C9A94D35BB3EB7721B7C0B821BF6196397B2CDCC8A8ADC306F15614590D1AC46`。尚未发布；
开屏与核心业务仍需 AutoCAD 2022 真机验收（双屏/DPI/减少动画/点击跳过/更新日志顺序，
U1F/U1U/XSTS/U1PDF 冒烟）。
