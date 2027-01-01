# UNCAD 贡献指南

维护对象为 UNCAD（D-070，AutoCAD 2022 / Windows x64 / .NET Framework 4.8）。

## 开始之前

按 [AGENTS.md](AGENTS.md) 的阅读顺序了解现有业务决策；[开发规范](docs/DEVELOPMENT.md) 与 [架构决策](docs/DECISIONS.md) 优先于本指南。先关联 Issue（小型改动可在 PR 中说明），从最新 main 建立短生命周期分支，例如 feat/u1u-review、fix/boq-write、docs/release-guide。

## 提交与审查

建议使用 Conventional Commits 风格：feat(scope)、fix(scope)、refactor(scope)、docs(scope)、test(scope)、ci(scope)、chore(scope)。提交应聚焦一个目的；不要提交客户图纸、台账、授权信息、日志、安装包或编译产物。测试数据必须脱敏。建议以 Squash Merge 合并，确认无其他依赖后删除已合并分支。

行为变更必须提供针对性回归测试；按 AGENTS.md 先运行针对性测试，再运行全量测试。没有 AutoCAD 时，可运行 `dotnet build UNCAD.slnx -c Release -p:UseAutoCadNuGet=true`，但不得把编译或契约测试描述成真机验证。纯文档变更应检查链接、命令与现行决策的一致性。

PR 应说明风险、实际验证结果、未验证事项和回滚办法。涉及 DWG、FRAMEINFO、BOQ、安装器、授权或更新协议时，明确历史数据及客户端/服务端兼容性。版本调整遵循 D-032、D-064 与 [发布运维手册](docs/RELEASE-RUNBOOK.md)，不要手动修改版本字段或移动历史标签。

安全问题请阅读 [SECURITY.md](SECURITY.md)，不要在公开 Issue 中提交敏感材料。

## 文档维护与验收

| 要查什么 | 从哪里开始 |
| --- | --- |
| 当前状态、历史 | [项目状态](docs/PROJECT_CONTEXT.md) · [版本列表](CHANGELOG.md) · [历史索引](docs/archive/README.md) |
| 业务与实现 | [有效决策](docs/DECISIONS.md) · [工程核对](docs/ENGINEERING-RULES.md) · [模块](docs/ARCHITECTURE.md) · [开发](docs/DEVELOPMENT.md) · [已知边界](docs/KNOWN-ISSUES.md) |
| 维护与依赖 | [命令矩阵](docs/COMMAND-AUDIT.md) · [代码健康](docs/CODE-HEALTH.md) · [依赖](docs/DEPENDENCIES.md) · [SQLite 与 JSON 选型](docs/ADR-023-LIBRARY-REUSE.md) · [UI 设计](docs/UI-3.0-DESIGN.md) |
| QA | [托管测试](docs/HOSTED-TESTS.md) · [逐回路样本](docs/GOLDEN-FIXTURES.md) · [性能](docs/BENCHMARKS.md) · [桌面评审](docs/FILL-REVIEW-MODELESS.md) · [结果页](docs/RESULT-OUTPUT-NAVIGATION.md) |
| 交付 | [发布流程](docs/RELEASE-RUNBOOK.md) · [治理取证](docs/REPOSITORY-GOVERNANCE.md) · [安全](SECURITY.md) |

在 Git 工作树用 Python 3.9+ 标准库执行，不依赖 AutoCAD。Windows 可用 `py -3`。脚本只读，不触发构建或发布。

```sh
python3 scripts/governance/test_check_docs.py -v
python3 scripts/governance/check_docs.py
python3 scripts/governance/check_docs.py --history --strict
```

- 默认检查已跟踪和未忽略的 Markdown。查常用单行链接、简单换行地址、图片、显式引用定义、带引号 HTML 属性、标题及行号范围。未使用的引用定义不算索引入口。兼查离线指南的 `docs/` 图片、上下文脚本的显式路径与测试模式。Markdown 中示例代码围栏不作链接。没有实现完整 Markdown 解析器。
- 对照版本定义、产品标签、清单及状态页的“源码版本”行。核对可见状态行、发布包四段版本、标签、ZIP 文件名及摘要格式，允许源码领先已发布包。没有下载包或复算其哈希。检查常见中英文当前版本声明、决策标题编号和原有编号缺口。新决定接续编号，保留修订来源。决策正文语义、合订全文原样保留及测试真伪另做逐条比对，不能用 lint 代替。
- 历史记录仍检查本地链接，旧状态不参与现行版本判定。新档案放 `docs/archive/` 并补索引。发布说明按脚本路径保留，旧版在历史索引登记。旧稿中的其他仓库路径、报告名与已迁移文件名可能触发 `review`，须说明去向，不能只为通过而删除原记录。
- 合订历史说明按版本保留 `v1-9-0` 一类锚点，在逐版索引登记。生成的 Markdown 用输出名链接到 PowerShell 的 `Join-Path` 定义行，检查脚本核对文件名。跨仓审计引用按指定仓库、提交和文件名核对，远端存在性须另验。
- `--history` 需普通完整克隆（非浅克隆）。检查本仓固定历史链接。PR #67 的[评审基线](docs/archive/README.md#评审与审计)由归档文本差量与主线历史在隔离的临时 Git 目录复核，单列还原链接数 `restored`。不需要额外分支或私有引用。缺历史或还原不符时报错。默认模式不核验固定提交。脚本不联网。`--root` 可指定另一克隆以复查基线。
- `error` 使退出码为 1，`--strict` 还将人工复核项计为失败。输入或工具错误返回 2。记录实际命令、来源版本、环境与未执行项，严格模式有复核项时不得称全绿。

保留验收者原有措辞与来源。注明提交或包摘要、受测范围、失败和未覆盖项。区分维护者本机测试、GitHub 托管作业、真实 Core Console、离屏 WPF 与交互式 Windows 桌面。Linux 静态检查只能说明文档和路径。不得把旧结果贴到新候选上。
