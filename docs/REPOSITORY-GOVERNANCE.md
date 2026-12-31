# 仓库治理实施清单

> 以下设置、执行结果和未决项以 2026-12-15 的核对为限，不能据此推断实时配置。3.9.0.2 是否单发在当时仍待定，后续[历史记录](archive/project-context-c3bcfb8.md#status)记为未单独发布。发布状态查[项目状态](PROJECT_CONTEXT.md)，操作查[发布手册](RELEASE-RUNBOOK.md)。

本文件记录仓库治理的**已实施设置**与仍待完成的事项。2026-12-15 起，“main 分支保护与必需 CI”已由维护者在 `sumce/UNCAD` 实际启用并验证；其余未勾选条目仍是待办或提案，不代表已经生效。发布侧的一次验证、同一产物多渠道追溯见第 2 节与 `docs/RELEASE-RUNBOOK.md`。

## 1. main 分支保护与必需 CI（#35，已实施 2026-12-15）

### 1.1 变更前状态（2026-12-15 复核，基线 main `01f68ddcaf3e4c9d65b8b50f25baa294d24ec19c`）

| 项目 | 变更前 |
| --- | --- |
| `GET /repos/sumce/UNCAD/branches/main/protection` | HTTP 404 `Branch not protected` |
| `GET /repos/sumce/UNCAD/rulesets` | `[]` |
| 合并方式 | `mergeCommitAllowed=true`、`squashMergeAllowed=true`、`rebaseMergeAllowed=true` |
| 合并后删除分支 | `deleteBranchOnMerge=false` |
| main 最近 commit 的 check-runs | `build`（`build-hosted` / job `build`）、`semantic-guard`（`architecture-semantic` / job `semantic-guard`），两者 `app_id=15368`（GitHub Actions），均 `completed/success` |
| Actions 权限 | `enabled=true`、`allowed_actions=all`、`sha_pinning_required=false`；默认工作流权限 `read`；`can_approve_pull_request_reviews=false` |

### 1.2 已启用规则集

- 名称：`main-protection`，规则集 ID `29536371`，地址：<https://github.com/sumce/UNCAD/rules/29536371>
- payload：`scripts/governance/main-ruleset.json`（本次实际提交的 API body；API 另按默认补全 `require_extra_approval_for_unattributed_changes=true`，已写入 payload 以与实际 GET 一致）
- 目标：`branch`，强制状态：`active`，适用 ref：`refs/heads/main`
- `bypass_actors=[]`；`current_user_can_bypass="never"`；**不设常驻绕过名单**
- 规则：

| 规则 | 参数与作用 |
| --- | --- |
| `deletion` | 禁止删除 `main` |
| `non_fast_forward` | 禁止强推/非快进更新 `main` |
| `pull_request` | 必须经 PR 合并；`required_approving_review_count=0`（单人维护不强制独立审批）；`require_code_owner_review=false`；`require_last_push_approval=false`；`dismiss_stale_reviews_on_push=false`；`required_review_thread_resolution=true`（未解决的 review thread 阻止合并）；`allowed_merge_methods=["squash"]`；API 默认 `require_extra_approval_for_unattributed_changes=true` |
| `required_status_checks` | 必需上下文恰好为 `build` 与 `semantic-guard`，`integration_id=15368`（GitHub Actions）；`strict_required_status_checks_policy=false`（不要求分支时刻保持最新，只要该 head 上两项检查成功） |
| `required_linear_history` | 禁止 merge commit，保持线性历史（与 squash-only 一致） |

### 1.3 仓库合并设置（同次变更）

- 变更前：merge/squash/rebase 全开，合并后不删分支。
- 变更后：`allow_squash_merge=true`、`allow_merge_commit=false`、`allow_rebase_merge=false`、`delete_branch_on_merge=true`（`gh repo view` 复核：`squashMergeAllowed=true, mergeCommitAllowed=false, rebaseMergeAllowed=false, deleteBranchOnMerge=true`）。
- 影响：**main 的所有后续合并必须走 PR + 绿色 `build`/`semantic-guard`，并以 squash 合并**（`gh pr merge <n> --squash`）；合并后远端 head 分支自动删除。直接 push、强推、删除 `main` 均被拒绝；`--admin` 也不能绕过（`current_user_can_bypass=never`）。PR 作者/维护者需要解决 review thread 才能合并；单人维护无需他人 approval。

### 1.4 必需检查为什么是这两项

- `build`：`.github/workflows/build-hosted.yml` 的 `pull_request` 工作流，在 GitHub 托管 `windows-latest` 上执行 Release 编译（Autodesk NuGet 引用）、架构报告、TRX 门禁自检、SourceContract 与 PureBehavior 两层测试；对应 main 上实际 check-run 名称恰为 `build`。
- `semantic-guard`：`.github/workflows/architecture-semantic.yml` 的 `pull_request` 工作流，在 GitHub 托管 runner 上跑分析器测试 + 编译诊断 + 新增语义违规门禁；实际 check-run 名称为 `semantic-guard`。
- **不设为必需**：
  - `test`（`.github/workflows/tests.yml`）：自托管 `[self-hosted, Windows, X64]`，且**只有 `workflow_dispatch` 触发**，当前 runner 未注册；手动工作流不适用于合并门禁。
  - `report`（`.github/workflows/code-health.yml`）：文档明确为 advisory，不因发现项失败，不适合作为阻断检查。
  - 外部应用（如 CodeRabbit）产生的 check 也不是必需检查。
- 不可信 fork 保护：`tests.yml` 无 `pull_request` 触发，fork PR 无法在自托管机器上执行；`build-hosted`、`architecture-semantic`、`code-health` 的 `pull_request` 均使用 GitHub 托管 `windows-latest`，`permissions: contents: read`，仓库默认工作流权限为 `read`。fork PR 工作流审批设置未通过 API 核实（未找到可读端点），但自托管触发面已由 `workflow_dispatch` 限定；不要给 `tests.yml` 增加 `pull_request`/`pull_request_target` 触发。

### 1.5 验证证据（实际 API 与受控 PR）

变更后复核（`gh api`）：

- `GET /rulesets/29536371`：`enforcement=active`、`bypass_actors=[]`、`current_user_can_bypass=never`、5 条规则齐全。
- `GET /rules/branches/main`：返回上述 5 条规则（`ruleset_id=29536371`）。
- `GET /branches/main`：`protected=true`；经典 branch protection 仍为空/未启用（`enabled=false`），保护由 ruleset 提供。
- `GET /repos/sumce/UNCAD`：`allow_squash_merge=true`、`allow_merge_commit=false`、`allow_rebase_merge=false`、`delete_branch_on_merge=true`。

**失败检查阻止合并（受控测试，不破坏 main）**

- 临时分支 `test/ruleset-proof-failing-check` @ `fcc2a914c5ac5aa6a607fc733d3f5332dc0a6d62`，故意加入编译错误；PR #49。
- 必需检查：`build` = `FAILURE`（run 49435971163）、`semantic-guard` = `FAILURE`（run 49435971120）。PR 状态：`mergeable=MERGEABLE`、`mergeStateStatus=BLOCKED`。
- `gh pr merge 49 --squash` 被拒绝（退出码 1）：`X Pull request sumce/UNCAD#49 is not mergeable: the base branch policy prohibits the merge.`
- PR #49 已关闭、远端分支已删除（GET 分支返回 404）、`mergedAt=null`；main 仍为 `01f68dd`。

**绿色检查允许正常流程（启用后首次真实合并）**

- PR #50（仅文档 [docs/SERVER-CLIENT-AUDIT.md](https://github.com/sumce/UNCAD/blob/04da4d8930a0ccaf804f848f1bbd65ad51b9bedd/docs/SERVER-CLIENT-AUDIT.md)，head `58fe8afda00a46c7e389ee4b6918fafde94a7250`）在启用后通过正常 PR 流程合并。
- 检查：`build` = `SUCCESS`、`semantic-guard` = `SUCCESS`（外部 `CodeRabbit` 为 skipped，非必需）；0 个 review/approval；合并前 `mergeStateStatus=CLEAN`（由维护者 lead 观察并执行合并）；squash 合并成功，合并提交 `04da4d8930a0ccaf804f848f1bbd65ad51b9bedd`（单父提交 `01f68dd`），合并人 `sumce`，合并时间 `2026-12-15T01:17:08Z`；远端 head 分支 `docs/server-client-audit` 已自动删除（404）；main 已更新为 `04da4d8`。

### 1.6 紧急恢复与回滚

规则不设常驻 bypass；`--admin` 不可绕过。紧急情况（如 GitHub Actions 故障导致必需检查无法完成、或必须立即修正 main）按以下顺序处理，并在 #35/变更记录中写清原因、时间、操作人：

1. **优先临时禁用规则集**（保留规则配置，恢复最快；已在临时 tag 规则集上验证该 API 行为，未对 main 规则集执行过禁用）：
   ```powershell
   gh api -X PUT repos/sumce/UNCAD/rulesets/29536371 -f enforcement=disabled
   # 紧急合并/推送并完成修复后立即恢复：
   gh api -X PUT repos/sumce/UNCAD/rulesets/29536371 -f enforcement=active
   gh api repos/sumce/UNCAD/rulesets/29536371 --jq '{enforcement,bypass_actors,current_user_can_bypass}'
   ```
   也可在 GitHub UI：Settings → Rules → Rulesets → `main-protection` → Enforcement status → Disabled/Active。
2. **只临时去掉必需检查**（CI 外因故障时影响最小）：通过 UI 编辑 `main-protection` 的 `Require status checks to pass`；或 GET 完整规则集、修改 `rules` 后 `gh api -X PUT repos/sumce/UNCAD/rulesets/29536371 --input <完整 JSON>`。事后必须恢复 `build` + `semantic-guard` 并 `GET` 核对。
3. **规则集被误删时重放 payload**：
   ```powershell
   gh api -X POST repos/sumce/UNCAD/rulesets --input scripts/governance/main-ruleset.json
   ```
   核对返回 `id`/`enforcement` 与 `GET /rulesets`，更新本文档中的规则集 ID。
4. **合并方式被误改时恢复**：
   ```powershell
   gh api -X PATCH repos/sumce/UNCAD -F allow_squash_merge=true -F allow_merge_commit=false -F allow_rebase_merge=false -F delete_branch_on_merge=true
   ```
5. 最后手段（不推荐）：`gh api -X DELETE repos/sumce/UNCAD/rulesets/29536371`，随后按第 3 步重建；删除期间 main 无保护。
6. 回滚原则：不得强推/重写 main、不得移动已发布 tag 或覆盖历史安装包；规则集变更本身可由管理员 revert/重新启用并复核。文档 PR 可用普通 revert。

### 1.7 待完成 / 未核实

- [ ] Actions 安全加固：`sha_pinning_required=false`，`actions/checkout@v4`、`actions/setup-dotnet@v4`、`actions/upload-artifact@v4` 尚未固定到完整 commit SHA；评估第三方 Action 固定 SHA 与 GitHub Actions 允许列表。
- [ ] 依赖与安全功能：`secret_scanning`、`dependabot_security_updates` 等当前为 disabled；评估开启私密漏洞报告、依赖告警（与 #22 依赖清单/SBOM 协同）。
- [ ] fork PR 工作流审批设置未在 API 层核实；保持 `tests.yml` 仅手动触发，不给自托管 runner 增加不可信触发面。
- [ ] 自托管 runner 尚未注册（`tests.yml` 保持手动）；注册后仍不得让不可信 fork PR 触发。
- [ ] 不可变 tag、产物签名/证明（SLSA/attestation）尚未实施；见 2.7 与 `docs/RELEASE-RUNBOOK.md`。

## 2. 版本与产物（#36，部分实施 2026-12-15）

现行 D-032 为四段式产品版本，不是标准 SemVer；本次**未改动**版本协议、版本文件、tag 或 release notes。Tag 与每次补丁产物的精确追溯仍然分离：补丁不新开 tag，但每次发布产物现在由发布清单和只追加发布记录绑定。

### 2.1 已实施：build-once / promote-same-artifact 追溯

- `release.ps1` 在生成 ZIP 的同时写出 `artifacts\Pro\UNCAD-Pro-v<四段版本>.manifest.json` 与 `artifacts\Pro\evidence\<base>\`：
  - 绑定：源 commit（及 branch、`dirty`、tag、tag commit）、四段版本与 `VersionLabel`、ZIP 文件名/SHA-256/字节数、bundle `checksums.sha256` SHA-256、真实证据（`dotnet test` TRX 计数与 TRX 文件哈希、PERF_SMOKE/migration 报告文件哈希、VerifyPackage 两次结果）、工具链（dotnet SDK、MSBuild、OS、PowerShell、Release、`buildMode`、AutoCAD 引用方式）、渠道资格、构建操作者、时间戳。
  - 完整本地门禁（未带 `-PackageOnly`，未用 `-SkipPerf`/`-SkipMigration`）才标记 `verification=full` 且 `channels=["website","github-release"]`；`-PackageOnly`/`-Dev`/跳过门禁的清单渠道为空且不可发布。
  - 证据文件在门禁全部通过后才移入最终目录；失败运行不覆盖既有 `manifest + evidence` 对。
- `tools/publish-release.ps1` 上传前逐项校验清单与 ZIP：版本/标签一致（D-032 四段）、期望 commit、源树非 dirty、渠道资格、ZIP 文件名/SHA-256/字节数、bundle 哈希、测试 TRX 证据（文件存在且哈希/字节一致、计数为干净通过）、PERF/MIGRATION 报告证据、VerifyPackage 结果、`verification=full`、`buildMode=local`、操作者/时间戳；并要求发布审批 `-ApprovedBy` + `-ApprovalRef`（审批在发布时记录，不在构建设备上预填）。
- 发布记录为只追加 JSONL（默认 `artifacts\Pro\publish-history.jsonl`；模拟在 `-SimStateRoot\publish-history.jsonl`），绑定清单 SHA-256、ZIP SHA-256/字节数、commit/tag、渠道、操作者、审批人/依据/时间、`previousLatest`/`latestAfter`/`latestChanged`、失败阶段与错误。
- 失败安全：校验在联网前完成；上传后先校验服务端回传 SHA/大小 → 启用版本 → 匿名下载校验 ZIP → 才切换 `isLatest`；切换后回读 `/api/releases/latest` 不一致则回滚到上一个 latest（或撤销本次启用），仍失败则报 `LATEST_VERIFY_FAILED`。任何上传/下载校验/切换失败都不改变官网 latest。
- 同版本覆盖：相同哈希重发为幂等（`result=idempotent`），不改变内容；不同/未知哈希必须显式 `-AllowReplaceExisting`，且覆盖前必须下载并校验旧产物、归档到 `history\<version>\<旧SHA>\`，记录 `replacedPrevious`；无法归档则拒绝覆盖。其他历史版本行与安装包保持不动。
- 本地/staging 模拟：`-Simulate -SimStateRoot <目录>` 在本地模拟服务端（`releases.json`、`packages/`、`history/`、`publish-history.jsonl`），复刻真实流程与 latest 回退语义；`-SimulateFailureAt` 仅模拟模式可用。回归测试 `scripts/test-release-provenance.ps1` 在 Windows PowerShell 5.1 与 PowerShell 7 上均通过 106 项断言（SHA 不匹配、版本/commit 不匹配、证据缺失/跳过/TRX 缺失/package-only、dirty、缺审批、渠道不允许、同版本不同产物、幂等重发、`-NoLatest`、Upload/Download/Latest 失败 latest 不变、LatestVerify 回滚且回读确认恢复、同一产物晋升 website+github-release）。
- 本地完整门禁实测（2026-12-15，干净提交 `2246a9718e80b711f5ad4fdf2841bda65da85589`，本分支）：`release.ps1 -NoRestore` 通过 → Release 测试 2121/2121（failed 0、skipped 0，TRX 1 份 2,765,201 字节）、PERF_SMOKE PASS、MIGRATION_SELFTEST PASS、VerifyPackage bundle+staging PASS；产出 `UNCAD-Pro-v3.9.0.2.zip`（10,451,755 字节，SHA-256 `b3af01f8a374941a18021c72f645b5dffbc91bcba1e396a78d8fdf06e7173ea1`）与清单 SHA-256 `2c9cf9c45bdc4ea2356a363fc03472a8c516bfdb53277052c43ee89533e7595c`（`source.dirty=false`、`verification=full`、`channels=["website","github-release"]`、commit `2246a97…`）。同一真实清单+ZIP 在本地模拟中先后通过 website 与 github-release 渠道（相同产物/清单 SHA、同一 commit，latest 仅 website 变更）。该产物只在本地 `artifacts/`，**未发布**；`artifacts/` 与证据不入库。
- 真实发布：**未执行**（管理员密码缺失，且 3.9.0.2 是否发布仍待维护者决定）；未创建/移动 tag；未改动 `PROJECT_CONTEXT` 版本状态。

### 2.2 渠道与同一产物晋升

- 清单的 `channels=["website","github-release"]` 表示该产物有资格晋升到两个渠道；ZIP 的 SHA-256/字节数、commit、版本是渠道无关的同一身份。
- website 渠道由 `tools/publish-release.ps1 -Channel website` 自动化（真实路径未执行，因无密码/未授权发布）。
- github-release 渠道：当前 `release.yml` 仍在 tag 推送时 `-PackageOnly` **重新构建**，不等于同一产物；本次未改工作流（不在本任务范围）。`publish-release.ps1 -Channel github-release` 目前只在 `-Simulate` 中记录/校验晋升，正式模式明确拒绝（`CHANNEL_NOT_AUTOMATED`，不联网、不发布）。正式晋升 GitHub Release 应按 `docs/RELEASE-RUNBOOK.md` 用同一 ZIP+清单手动/后续工作流附加，并核对 SHA-256。
- 3.9.0.2 单独发布还是累计到 3.10.0 验收后发布：仍为维护者/运维决定，本任务不选边、不发布。

### 2.3 待完成 / 未验证

- [ ] 真实服务端 staging/production 发布未运行（无管理员密码、未获发布授权）；真实 `/api/admin/releases` 分页、启用/切换 latest、回滚命令仅按 `sumce/UNCAD-Server` 当前源码与既有脚本协议实现，未在线上验证。
- [ ] GitHub Release 渠道自动化与 `release.yml`“复用已验证 ZIP 而非重建”尚未实现，需要单独修改工作流并审批。
- [ ] 补丁不可变 tag、产物签名/证明机制需正式修订 D-032，未实施。
- [ ] 依赖清单/SBOM 复用 #22；本地证据/发布记录保留策略（保留期限、备份）仍需运维约定。
- [ ] 旧版本兼容与降级验证、客户端更新记录审计仍按原清单推进；未知标为未验证。

## 3. 其余治理清单（仍为待办/提案）

- [ ] 审计所有远程 tag、Release、实际构建 commit、完整四段版本及客户端更新记录。
- [ ] 评估每个实际发布补丁创建不可变 tag 的方案；这需要正式修订 D-032 及测试/发布脚本，不在本次实施。
- [ ] 审计 Bump-Version.ps1 多文件修改失败后的恢复，以及版本号回退、并发推进、发布说明默认测试结果是否可能误报。
- [ ] 核对客户端与服务端 API、更新协议、旧客户端及数据迁移兼容矩阵；未知标为未验证。
- [ ] 确认仓库授权政策与第三方声明，尤其是内置 LA 批量打印；由权利人决定许可证，不自动添加授权。
- [ ] 评估 Actions 权限最小化、第三方 Actions 固定 SHA、依赖告警与私密漏洞报告（见 1.7）。

## 4. 回滚

设置变更逐项记录旧值并验证 PR 流程，文档 PR 可通过 revert 撤回。不得重写 main、移动已发布 tag 或覆盖历史安装包。客户端降级前须验证数据格式兼容并备份 DWG、BOQ 等用户数据。规则集/合并设置的紧急恢复见 1.6；发布失败/覆盖/回滚见 `docs/RELEASE-RUNBOOK.md` 第 6 节。
