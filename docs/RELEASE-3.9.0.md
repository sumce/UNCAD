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
