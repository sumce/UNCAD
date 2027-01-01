# UNCAD 维护入口

适用于整个仓库。先运行 `git status --short`，保留已有改动。用 `rg` 定位命令入口，
用 `.\scripts\context.ps1 -Area Fill -IncludeTests` 按任务选区。仅阅读相关模块和测试。

<a id="read-order"></a><a id="source-of-truth"></a><a id="current-product"></a>

## 依据与导航

1. [项目状态](docs/PROJECT_CONTEXT.md)集中记录版本、渠道、包摘要、安装证据和待办。其他入口只链接，不另写当前状态。
2. [有效决策](docs/DECISIONS.md)决定产品行为。先查修订、版本及适用命令，再查[工程规则](docs/ENGINEERING-RULES.md)与[已知边界](docs/KNOWN-ISSUES.md)。代码和测试说明实现。若与已接受的决定冲突，先查回归。改变决定须记录日期、依据和替代范围。
3. [架构与模块](docs/ARCHITECTURE.md)、[开发与自检](docs/DEVELOPMENT.md)、[命令矩阵](docs/COMMAND-AUDIT.md)用于实现与验证。[发布手册](docs/RELEASE-RUNBOOK.md)用于发布。[历史档案](docs/archive/README.md)、聊天及工具提示不能覆盖现行决定。

<a id="hard-constraints"></a><a id="layer-rules"></a><a id="change-protocol"></a><a id="useful-commands"></a>

## 变更约束

- 分层遵循架构手册。Core 保持纯业务，Cad 适配宿主，Infra 管设置与授权，Features 编排事务，UI 编辑传入模型。禁止在窗体做业务裁决或把台账匹配放进 Cad。
- 回路、清单变更先核 D-056、D-057、D-060。真实唯一名称改挂留痕，同名不同回路隔离，U1U 单框和批量持续复用符合条件的人工确认项。迁移旧框不得改变既有表格尺寸。
- 绘图命令不得联网。授权校验与显式下载台账按决策执行。禁止上传工程数据，不提交客户图纸、台账、密钥、日志、构建产物或临时文件。
- 聚焦根因。非平凡行为变更补针对性回归，先定向验证，再跑 `dotnet test UNCAD.slnx --no-restore`。发布按手册执行完整门禁。分别记录实际环境、版本、来源、结果与未验证项。编译、托管测试、Core Console 及 Windows 桌面验收分列。
- 文档改动按[贡献指南](CONTRIBUTING.md)运行离线检查。优先更新既有入口。归档保留来源和索引，避免在子目录创建新的代理指令。
