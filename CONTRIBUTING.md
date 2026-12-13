# UNCAD 贡献指南

维护对象为 UNCAD Pro（AutoCAD 2022 / Windows x64 / .NET Framework 4.8）。

## 开始之前

按 [AGENTS.md](AGENTS.md) 的阅读顺序了解现有业务决策；[开发规范](docs/DEVELOPMENT.md) 与 [架构决策](docs/DECISIONS.md) 优先于本指南。先关联 Issue（小型改动可在 PR 中说明），从最新 main 建立短生命周期分支，例如 feat/u1u-review、fix/boq-write、docs/release-guide。

## 提交与审查

建议使用 Conventional Commits 风格：feat(scope)、fix(scope)、refactor(scope)、docs(scope)、test(scope)、ci(scope)、chore(scope)。提交应聚焦一个目的；不要提交客户图纸、台账、授权信息、日志、安装包或编译产物。测试数据必须脱敏。建议以 Squash Merge 合并，确认无其他依赖后删除已合并分支。

行为变更必须提供针对性回归测试；按 AGENTS.md 先运行针对性测试，再运行全量测试。没有 AutoCAD 时，可运行 `dotnet build UNCAD.slnx -c Release -p:UseAutoCadNuGet=true`，但不得把编译或契约测试描述成真机验证。纯文档变更应检查链接、命令与现行决策的一致性。

PR 应说明风险、实际验证结果、未验证事项和回滚办法。涉及 DWG、FRAMEINFO、BOQ、安装器、授权或更新协议时，明确历史数据及客户端/服务端兼容性。版本调整遵循 D-032 与 [发布运维手册](docs/RELEASE-RUNBOOK.md)，不要手动修改版本字段或移动历史标签。

安全问题请阅读 [SECURITY.md](SECURITY.md)，不要在公开 Issue 中提交敏感材料。
