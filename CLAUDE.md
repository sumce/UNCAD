# Claude Code 操作速查

从 [AGENTS.md](AGENTS.md) 开始。查[项目状态](docs/PROJECT_CONTEXT.md)、[决策](docs/DECISIONS.md)、
[工程规则](docs/ENGINEERING-RULES.md)和[已知问题](docs/KNOWN-ISSUES.md)。工具提示不单列状态或裁决。

```powershell
git status --short
.\scripts\context.ps1 -Area Fill -IncludeTests
dotnet test UNCAD.slnx --filter "FullyQualifiedName~FrameRegionCollectorTests"
dotnet test UNCAD.slnx --no-restore
```

- [context.ps1](scripts/context.ps1) 支持 All、Fill、QuickLine、Layout、Stats、Search、Work、Settings、Submit。命令、图框身份、文件回滚与模块复用按[架构手册](docs/ARCHITECTURE.md)定位。
- 无 AutoCAD 时可用 `dotnet build UNCAD.slnx -p:UseAutoCadNuGet=true` 编译。引用程序集不能验证宿主行为。[托管测试层](docs/HOSTED-TESTS.md)与[真机自检](docs/DEVELOPMENT.md)分别取证。`dotnet test` 不运行 Core Console。
- `build.ps1` 会清理并同步 bundle，勿手改生成文件。版本按 D-032、D-039、D-064，发布权限与步骤按[发布手册](docs/RELEASE-RUNBOOK.md)。`-PackageOnly` 跳过运行时门禁。
- [文档检查与证据要求](CONTRIBUTING.md)适用于本入口。不要清理不明的未跟踪文件。
