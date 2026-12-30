<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/uncad-brand-dark.svg" />
    <img src="docs/assets/uncad-brand.svg" alt="UNSIAO UNCAD" height="56" />
  </picture>
</p>

<p align="center"><strong>UNCAD</strong> · 面向 <strong>AutoCAD 2022</strong>（Windows x64 / .NET Framework 4.8）的电气线路算量、图框清单填充、BOQ 汇总导出与批量排版插件。</p>

> 解压后双击 `快速上手.html` 看离线图解。维护与开发约定请以 [AGENTS.md](https://github.com/sumce/UNCAD/blob/main/AGENTS.md)、[项目状态地图](https://github.com/sumce/UNCAD/blob/main/docs/PROJECT_CONTEXT.md)、[架构决策记录](https://github.com/sumce/UNCAD/blob/main/docs/DECISIONS.md) 和 [开发规范](https://github.com/sumce/UNCAD/blob/main/docs/DEVELOPMENT.md) 为准。

---

## 运行环境

- **CAD 版本**：AutoCAD 2022（Windows 64 位）
- **运行时**：.NET Framework 4.8
- **在线登录**使用 Microsoft Edge WebView2，也可以手动验证账号。
- **Web 3D** 使用本机支持 WebGL 2 的浏览器，静态资源随插件安装，公司内部安装包另含定位库。无需安装 Node.js。

---

## 安装与升级

发布包（`artifacts/Pro/UNCAD-v<版本>.zip`）解压后包含插件包 `bundle/UNCAD.bundle` 与安装脚本，支持当前用户和全机安装：

1. 保存图纸并**关闭 AutoCAD 2022**（避免 `UNCAD.dll` 被占用）。
2. 在解压目录双击 **`setup.bat`** 按菜单提示安装，或直接在 PowerShell 执行：
   - 当前用户安装：`.\installer.ps1 -Mode InstallUser`
   - 所有用户安装（管理员）：`.\installer.ps1 -Mode InstallAll`
   - 校验已安装文件完整性：`.\installer.ps1 -Mode VerifyUser`
   - 卸载：`.\installer.ps1 -Mode UninstallUser`
3. 重新打开 AutoCAD 2022，界面顶部会自动加载 `UNCAD` 功能区选项卡。

---

## 常用命令一览

| 类别 | 命令 | 用途说明 |
| --- | --- | --- |
| **设置与数据** | `U1SET` | 打开配置中心（机台数据源、BOQ 输出目录、预留规则、图层与统计规则、日志等） |
| | `U1DATA` | 手动刷新已配置的机台 Excel/网络台账到本地 SQLite 快照 |
| | `UNC_LOGIN` / `U1A` / `U1HELP` | 账号授权登录 / 关于与版本更新说明 / 命令帮助 |
| **布线与标注** | `U1L` / `U1LX` / `U1UL` | 绘制并标注电缆路线（含传统兼容命令 `UNL`、`UNLX`）、毫米标归位对齐 |
| | `U1R` / `U1B` | 拱桥开洞（兼容 `UNR`）/ 绘制软管与尺寸标注 |
| | `U1Q1` / `U1Q2` / `U1Q4` | 桥架尺寸与长度标注（兼容 `UNQ1`、`UNQ2`、`UNQ4`） |
| | `U1C` / `U1C20` / `U1C25` / `U1C38` / `U1C51` | 线管规格与长度标注（含固定 BOQ 管径快捷命令） |
| | `U1DT` / `Xauto` | 尺寸标注转文字 / 等轴测线路自动布线（兼容 `UNADD`） |
| **图框与统计** | `U1F` | **重新定义填充**：清空图框旧属性并按当前选择重新写入清单、块属性与 `FRAMEINFO` JSON |
| | `U1U` | **增量更新与批量核对**：单框或批量更新图框、可选 Web 3D 回路重建、支持跨 DWG 复制搬场重绑与同名回路选择 |
| | `U1S` / `XSTS` | 按整机校验提交 BOQ 与 `DATA` 汇总表 / 图框覆写与图纸覆盖率统计窗口 |
| | `XSEARCH` | 搜索文字、块属性、表格、标注、块名和图层。粘贴清单可按顺序逐项查找，F3 连续定位，一键复制未找到的项 |
| | `XWORK` | 点一张图框核对整机，补选遗漏项。可跨机台核对、更新、提交或出图，也可只处理已核齐机台 |
| | `XTRACE` / `XDIFF` / `XCHECK` | 追查工程量来源、对比长度和台账变更、逐项定位问题。可将当前筛选结果另存为 Excel |
| **排版与出图** | `XLAYOUT` / `Xmerge` | 按机台/完整性/上游编号自动排版图框（支持导入清单筛选与结果导出）/ 跨文件批量合图 |
| | `U1DWG`（`U1D`）/ `U1PDF` / `U13D` | 按机台导出 DWG / 批量出图与合并 PDF / 多图框按轴位对齐及 3D 总览 |
| | `U1BP` | 批量打印（内置 LA 批量打印，MIT）：图框库/矩形框/单张，输出 PDF/PNG/JPG/DWF 或按图框拆 DWG |

要查看三维线路，请在 `U1SET` 的「界面与启动」启用本机 Web 服务，保存后在 `U1U` 确认页点「打开 Web 3D」。默认端口值 0 自动选择空闲端口，服务只监听 `127.0.0.1`。网页手动打开，可跟随当前图框或独立核对其他回路。单独查盘柜、母线和插接口时，可从同一设置页打开。网页只读，关闭确认页后清除本批路线。

U1F、U1U 主评审窗口打开时可以平移、缩放查看图纸。若修改图纸后提示计划失效，可复制输入并重新运行命令。选择的回路不全时，默认跳过该机台的 BOQ，U1U 可在确认窗口选择强制输出。批量 U1U 会清空已有清单时，须单独确认范围。XLAYOUT 会排版所有已勾选项，包括筛选后隐藏的项目。

### 从图框找到要改的线

1. 选一张已填图框，输入 `XWORK`。点击「补选」，再按 F3 逐张查看异常。多台交付时，每台先选一张，切换「跨机台」或「仅已核齐」。
2. 点击「查工程量」，对照上次实测和本次实测。双击明细定位来源。也可以直接选中图中的一条标注执行 `XTRACE`。
3. 需要改标注时，`U1LX` 按 `S` 跳过、`R` 重复本次上一个手填值、`Z` 居中当前段。修改后按 F5 重新核对。

[查看图文指南与设置](docs/RELEASE-4.0.0.md) · [下载安装包](https://github.com/sumce/UNCAD/releases/latest)

![模拟图纸与 XWORK 机台工作台](docs/assets/workbench.png)

### U1PDF 批量出图

框选图框后执行 `U1PDF`，也可以先执行命令再选框。在确认窗口核对图框、机台、回路、上游、文件名及页码。每框一页，从上到下，同高度从左到右。搜索和排序只影响显示，未取消勾选的隐藏行仍会出图。要只打印当前筛选结果，点「仅选当前」后核对页数和文件数。选错可撤销。

- 默认按机台 ID 输出，例如 `M001\M001.pdf`。
- 全部合并时可以自定文件名，文件直接保存在本次输出目录。
- 逐框输出沿用原先的机台和回路命名规则。

纸张默认优先 A3，也可指定 A0 至 A4。自动适配优先使用满版纸，等比居中，最窄边约 2 毫米。也可输入 `1:100` 等固定比例，超出可打印范围会提示失败。保存前会逐页检查画面，发现空白时保留原文件。重出成功后同名文件会被整份替换，补打时请勾选需要保留的全部页面。

---

## 开发与构建

公开源码不包含公司测绘数据。没有内置定位库时，U1U 可通过 `U1SET` 导入定位表，缺少精确定位时使用轴位信息。内部构建可在编译前将授权的 `FabReference.tsv.gz` 放入 `src/UNCAD/Resources/`，请勿将该文件或包含它的内部安装包上传至公开仓库。

- **按模块定位源码与测试**：`.\scripts\context.ps1 -Area <区域>`（如 `Fill`、`QuickLine`、`Layout`、`Work`）
- **本地全量测试**：`dotnet test UNCAD.slnx --no-restore`（或 `.\scripts\ci-local.ps1 -NoRestore`）
- **无本机 AutoCAD 的纯编译检查**：`dotnet build UNCAD.slnx -p:UseAutoCadNuGet=true`
- **完整发布打包（含真机 AutoCAD 门禁）**：`.\release.ps1 -NoRestore`（详见 [发布运维手册](https://github.com/sumce/UNCAD/blob/main/docs/RELEASE-RUNBOOK.md)）
- **版本更新说明**：[项目状态地图（当前版本及验证记录）](https://github.com/sumce/UNCAD/blob/main/docs/PROJECT_CONTEXT.md)
