<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/uncad-brand-dark.svg" />
    <img src="docs/assets/uncad-brand.svg" alt="UNSIAO UNCAD" height="56" />
  </picture>
</p>

<p align="center"><strong>UNCAD Pro</strong> · 面向 <strong>AutoCAD 2022</strong>（Windows x64 / .NET Framework 4.8）的电气线路算量、图框清单填充、BOQ 汇总导出与批量排版插件。</p>

> 维护与开发约定请以 [AGENTS.md](AGENTS.md)、[项目状态地图](docs/PROJECT_CONTEXT.md)、[架构决策记录](docs/DECISIONS.md) 和 [开发规范](docs/DEVELOPMENT.md) 为准。

---

## 运行环境

- **CAD 版本**：AutoCAD 2022（Windows 64 位）
- **运行时**：.NET Framework 4.8
- **可视化组件**：在线登录与 `U1U` 3D 路由预览使用 Microsoft Edge WebView2；若未安装 WebView2 运行时，3D 预览自动回退至内置 WPF 3D 渲染（登录可切换手动账号验证）

---

## 安装与升级

发布包（`artifacts/Pro/UNCAD-Pro-v<版本>.zip`）解压后包含插件包 `bundle/UNCAD.bundle` 与安装脚本，支持当前用户和全机安装：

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
| | `U1U` | **增量更新与批量核对**：单框或批量更新图框、3D 路由预览核对、支持跨 DWG 复制搬场重绑与同名回路选择 |
| | `U1S` / `XSTS` | 按整机校验提交 BOQ 与 `DATA` 汇总表 / 图框覆写与图纸覆盖率统计窗口 |
| | [`XSEARCH`](docs/RELEASE-3.10.2.md) | 查找当前空间或选区内的文字、块属性、表格、标注、块名和图层。按 Enter 连续定位，Shift+Enter 回到上一处 |
| | `XWORK` 机台工作台（试用） | 点一张图框，列出当前空间的同机台图框。补选唯一匹配的遗漏项，双击定位，工作台内按 F3 查看下个异常。图上选中、更新或导出只使用当前机台勾选的图框 |
| **排版与出图** | `XLAYOUT` / `Xmerge` | 按机台/完整性/上游编号自动排版图框（支持导入清单筛选与结果导出）/ 跨文件批量合图 |
| | `U1DWG`（`U1D`）/ `U1PDF` / `U13D` | 按机台导出 DWG / 批量出图与合并 PDF / 多图框按轴位对齐及 3D 总览 |
| | `U1BP` | 批量打印（内置 LA 批量打印，MIT）：图框库/矩形框/单张，输出 PDF/PNG/JPG/DWF 或按图框拆 DWG |

U1F、U1U 主评审窗口打开时可以平移、缩放查看图纸。若修改图纸后提示计划失效，可复制输入并重新运行命令。选择的回路不全时，默认跳过该机台的 BOQ，U1U 可在确认窗口选择强制输出。批量 U1U 会清空已有清单时，须单独确认范围。XLAYOUT 会排版所有已勾选项，包括筛选后隐藏的项目。

### U1PDF 批量出图

框选图框后执行 `U1PDF`，也可以先执行命令再选框。在确认窗口核对图框、机台、回路、上游、文件名及页码。每框一页，从上到下，同高度从左到右。搜索和排序只影响显示，未取消勾选的隐藏行仍会出图。要只打印当前筛选结果，点「仅选当前」后核对页数和文件数。选错可撤销。

- 默认按机台 ID 输出，例如 `M001\M001.pdf`。
- 全部合并时可以自定文件名，文件直接保存在本次输出目录。
- 逐框输出沿用原先的机台和回路命名规则。

纸张默认优先 A3，也可指定 A0 至 A4。自动适配优先使用满版纸，等比居中，最窄边约 2 毫米。也可输入 `1:100` 等固定比例，超出可打印范围会提示失败。保存前会逐页检查画面，发现空白时保留原文件。重出成功后同名文件会被整份替换，补打时请勾选需要保留的全部页面。

---

## 开发与构建

- **按模块定位源码与测试**：`.\scripts\context.ps1 -Area <区域>`（如 `Fill`、`QuickLine`、`XLayout`）
- **本地全量测试**：`dotnet test UNCAD.slnx --no-restore`（或 `.\scripts\ci-local.ps1 -NoRestore`）
- **无本机 AutoCAD 的纯编译检查**：`dotnet build UNCAD.slnx -p:UseAutoCadNuGet=true`
- **完整发布打包（含真机 AutoCAD 门禁）**：`.\release.ps1 -NoRestore`（详见 [发布运维手册](docs/RELEASE-RUNBOOK.md)）
- **版本更新说明**：[项目状态地图（当前版本及验证记录）](docs/PROJECT_CONTEXT.md)
