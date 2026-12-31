# RELEASE Runbook（发布运维手册）

面向 UNCAD 的正式/补丁发布。事实来源：`release.ps1`、`build.ps1`、
`installer.ps1`、`tests/UNCAD.CadIntegration/run.ps1`、`scripts/Bump-Version.ps1`、
`scripts/release-provenance.ps1`、`tools/publish-release.ps1`、
`scripts/test-release-provenance.ps1`（以脚本为准，本手册只做操作化）。
发布追溯设计见[治理记录](REPOSITORY-GOVERNANCE.md)第 2 节。

## 1. 前置条件

| 条件 | 说明 |
| --- | --- |
| AutoCAD 2022 本机安装 | 真机门禁走 `accoreconsole.exe`。默认路径 `D:\Program Files\Autodesk\AutoCAD 2022`，不同机器用 `run.ps1 -AutoCADDir` 覆盖（`release.ps1` 不透传，必要时先单独跑 `run.ps1` 验证） |
| dotnet SDK | 能构建 `UNCAD.slnx`（net48 / x64），并运行 `dotnet test` |
| 干净工作树 | `git status --short` 无未预期改动；本地已有指向 HEAD 或祖先的同线功能版本 tag（正式版门禁要求） |
| 服务端管理员密码 | 仅上传发布用（`tools/publish-release.ps1`），打包本身不需要 |
| 发布审批 | `tools/publish-release.ps1` 要求 `-ApprovedBy` + `-ApprovalRef`（或环境变量 `UNCAD_RELEASE_APPROVED_BY`/`UNCAD_RELEASE_APPROVAL_REF`）；记录进发布记录 |
| 发布清单与证据 | `release.ps1` 与 ZIP 一起产出 `UNCAD-v<四段版本>.manifest.json` 和 `artifacts\Pro\evidence\<base>\`；发布时默认从 ZIP 同目录读取清单、从清单目录解析证据文件 |

## 1.1 GitHub Actions tag 发布

- 触发：推送 `v*` tag（或在 Actions 手动指定已有 tag）。
- `.github/workflows/release.yml` 在 `windows-latest` 上执行
  `.\release.ps1 -PackageOnly -NoRestore`：用 Autodesk NuGet 引用程序集编译，
  跳过单测/PERF_SMOKE/MIGRATION_SELFTEST，仍执行 bundle 校验、
  `installer.ps1 -Mode VerifyPackage`、版本/tag 一致性和打包；随后创建或更新
  GitHub Release，附 zip 与 `docs/RELEASE-X.Y.Z.md`。
- **完整门禁必须在推送 tag 前跑完**：`.\release.ps1 -NoRestore`（单测、性能、
  迁移）通过后才推送 tag。`-PackageOnly` 不是完整发布门禁。
- **`release.yml` 仍是重新构建，不是 build-once**：`-PackageOnly` 清单的
  `verification=package-only`、`channels=[]`，`publish-release.ps1` 会拒绝。
  需要把同一已验证 ZIP 晋升到 GitHub Release 时，按第 6.2 节使用本地完整门禁
  产出的 ZIP+清单；把工作流改为复用已验证产物需要单独审批。
- 现有 `v3.8.0` tag 早于本工作流与 `-PackageOnly` 脚本；该 tag 不能直接走
  release.yml，若需补发须单独评审，不移动历史标签。
- D-032 的“补丁不新开 tag”只适用于本地补丁；通过 `release.yml` 发布到
  GitHub Releases 的补丁版需要一个 tag 作为 Release 锚点（例如 `v3.8.0.9`），
  补丁复用该功能线的[发布说明](releases/RELEASE-3.8.0.md)。第 7 节的纯文档例外不产生发布。

## 2. 常规发布步骤

```powershell
git status --short          # 确认干净（发布清单记录 source.dirty；脏树产物不可发布）
# 版本推进、提交与本地标签准备见第 7 节和第 1 节，在干净的待发布提交上验证
.\scripts\Bump-Version.ps1 -Kind Verify
dotnet test UNCAD.slnx --no-restore        # 先跑一遍全量，尽早暴露
.\release.ps1 -NoRestore                   # 门禁全跑，出包 + 清单 + 证据
```

`release.ps1` 内部门禁按以下顺序执行，任何一步失败即终止：

| 顺序 | 门禁 | 内容与产物 |
| --- | --- | --- |
| 1 | 构建完整性 | `build.ps1` clean+build，同步 bundle（DLL、WebView2 loader、Web、BOQ 模板、XFrameTemplate.dwg），生成 `bundle\UNCAD.bundle\checksums.sha256`；随后校验 bundle 与构建输出逐文件 SHA256 一致（UNCAD.dll、XFrameTemplate.dwg、全部 `*.dll`） |
| 2 | 全量单测 | `dotnet test UNCAD.slnx -c Release --no-build` |
| 3 | PERF_SMOKE | `run.ps1 -Command UNCAD_PERF_SMOKE`（36 图框 + 3600 线大图上计时两条 U1U 热点读路径；预算默认 30s） |
| 4 | MIGRATION_SELFTEST | `run.ps1 -Command UNCAD_MIGRATION_SELFTEST`（四代图框迁移链断言：身份不丢、表格行列不改、旧属性移除等） |
| 5 | 包校验 | `installer.ps1 -Mode VerifyPackage`，对 bundle 与 staging 包各跑一次（payload 清单、checksums、命令清单、版本一致、LicenseExpiresUtc 必须为空） |
| 6 | 版本一致性 | `PackageContents.xml AppVersion` 与 `ProductMetadata.VersionLabel` 前三段一致（D-032）；Name=`UNCAD`、LicenseMode=Online；正式版另需 `docs\RELEASE-<X.Y.Z>.md` 非空 + tag `v<X.Y.Z>` 存在且为 HEAD 祖先 |
| 7 | 打包 | 压缩为 `artifacts\Pro\UNCAD-v<版本>[-Suffix].zip`，打印 SHA-256；除 bundle 外，根目录分发文件含安装、卸载与校验脚本、README 和 `快速上手.html`。另含五张插图与正式版说明，按 `$distributionFiles`、`$guideAssets` 和 `$releaseNote` 核对 |

#36 起，第 2/3/4/5 道门禁的**真实证据**随包保存，并写入同目录的发布清单：

- `artifacts\Pro\evidence\<base>\trx\*.trx`：全量单测 TRX。`release.ps1` 解析真实计数并要求 `total=executed=passed>0`、`failed=skipped=0`，否则中止；
- `artifacts\Pro\evidence\<base>\perf-smoke-report.txt`、`migration-selftest-report.txt`：由 `release.ps1` 设置 `%UNCAD_PERF_SMOKE_REPORT%` / `%UNCAD_MIGRATION_SELFTEST_REPORT%` 指向证据目录写出；门禁通过但报告缺失会中止；
- `artifacts\Pro\UNCAD-v<版本>[-Suffix].manifest.json`：绑定源 commit/branch/dirty/tag/tagCommit、四段版本与 `VersionLabel`、ZIP 文件名/SHA-256/字节数、bundle `checksums.sha256` 哈希、上述证据文件哈希、测试计数、三项门禁结果、工具链（dotnet SDK/MSBuild/OS/PowerShell）、渠道资格、操作者与时间戳。
- 证据先写到 `evidence\.pending-*`，全部门禁通过后才替换正式 `evidence\<base>`；失败运行不覆盖既有 manifest/证据。`-PackageOnly`/`-Dev`/`-SkipPerf`/`-SkipMigration` 产物标记非完整验证、`channels=[]`，`publish-release.ps1` 会拒绝。

### 用解压包复测宿主

在发布提交上，传入可信的完整 ZIP。回下载验证时用 GitHub 资产公布的 SHA-256。脚本调用包内 `VerifyPackage`，构建自检程序集。每个测试都复制包内模板和文件到新的临时目录，使用隔离的 AutoCAD 2022 Core Console 配置，首项核对加载中插件的路径和哈希。不会替换本机安装。报告写入 `tmp\package-<随机编号>`。

```powershell
.\tests\UNCAD.CadIntegration\test-package.ps1 -Zip $zip -ExpectedSha256 $sha -NoRestore
```

该扩展测试包含工作台、工程量、大图、标注、迁移、图框、排版、DWG、PDF 和性能基线。它独立于 `release.ps1` 的必跑门禁。随包提供的 `快速上手.html` 使用本地插图，放在安装目录外。

## 3. release.ps1 参数速查

| 参数 | 语义 | 约束 |
| --- | --- | --- |
| `-Suffix <string>` | 追加到包名后缀（默认空） | 仅命名，不影响门禁 |
| `-Configuration <string>` | 默认 `Release` | 仅允许 Release，其他值直接抛错 |
| `-NoBuild` | 跳过构建，复用现有输出 | 任何源文件/脚本/manifest/bundle 内容比 `UNCAD.dll` 新即拒绝（防旧产物出包）；bundle 与输出不一致也会拒绝 |
| `-NoRestore` | build/test 加 `--no-restore` | 需先还原过包 |
| `-SkipPerf` | 跳过 PERF_SMOKE 门禁 | 仅紧急发布；**须在发布记录中注明原因** |
| `-SkipMigration` | 跳过 MIGRATION_SELFTEST 门禁 | 仅紧急发布；**须在发布记录中注明原因** |
| `-Dev` | D-039 开发版通道：跳过"发布页 + git tag"门禁，其余门禁照常 | 仅 `VersionLabel` 为 `X.Y.Z-dev` 时可用；正式版携带 `-Dev` 直接抛错 |
| `-Operator <string>` | 写入 manifest.operator（默认 `UNCAD_OPERATOR` → `git config user.name` → OS 用户名） | 仅记录，不影响门禁 |
| `-SkipPerfReason <string>` / `-SkipMigrationReason <string>` | 记录到清单对应门禁的 `reason` | 仅记录；跳过门禁的产物仍不可被 `publish-release.ps1` 发布 |

`run.ps1` 侧还有 `-AutoCADDir` / `-InputDrawing` / `-Command`（默认 `UNCAD_COLOR_SELFTEST`；perf/migration 门禁的输入图纸取自 Release 构建输出的 `Resources\XFrameTemplate.dwg`）。

## 4. 门禁失败处置

| 线索 | 在哪读 |
| --- | --- |
| `%UNCAD_CAD_INTEGRATION_RESULT%` | `run.ps1` 设置的"结果文件路径"，夹具命令把 `PASS`（或 `FAIL+明细`）写入该文件；脚本要求内容恰为 `PASS`。结束后变量恢复原值、结果文件删除——排查靠下面的保留现场 |
| 保留的控制台日志 | 失败时 `run.ps1` 把 accoreconsole 完整控制台日志复制到 `tmp\<Command>-<runId>.cadlog.txt`，并在控制台打印"结果文件内容：[…]" |
| `%UNCAD_MIGRATION_SELFTEST_REPORT%` | 迁移自检的逐条断言明细写入该变量指向的文件；缺省写到临时目录。想固定位置，跑 `release.ps1` 之前先 `setx`/`$env:` 设置它 |
| `%UNCAD_PERF_SMOKE_REPORT%` | 性能冒烟各阶段耗时明细，同上，缺省临时目录；预算可用 `%UNCAD_PERF_SMOKE_BUDGET_MS%` 覆盖（默认 30000） |

`%UNCAD_MIGRATION_SELFTEST_SABOTAGE%` 支持 `RowHeight`（改错期望行高）与
`DropPreRead`（跳过迁移前 previous 读取）两种人为破坏模式。这是**断言自证
机制**——验证门禁的 FAIL 路径真的会拦（分别证明行高与"先读后迁"顺序契约
有守门），**不是修复开关，也不是绕过手段**；正常发布与排障都不要设置它。

失败处置顺序：看 `release.ps1` 控制台报错 → 读 `tmp\` 保留日志 / 报告文件 →
修复 → 原命令重试。紧急发布才允许 `-SkipPerf` / `-SkipMigration`，且必须在
发布记录中注明跳过原因。

`release.ps1` 运行时会把两个报告变量指到 `artifacts\Pro\evidence\.pending-*`；
若门禁失败，pending 证据保留在 `artifacts\`（已忽略，不入库），正式 manifest
和 `evidence\<base>` 不会被替换。手工单独运行 `run.ps1` 时仍可用原来的
`$env:` 覆盖报告位置。

## 5. 本地 CI 与远端兜底

| 层 | 载体 | 说明 |
| --- | --- | --- |
| 本地全量 | `scripts/ci-local.ps1` | 本地全量单测 + 执行数核对，日志落 `tmp/ci/` |
| 远端兜底 | `.github/workflows/tests.yml` | 手动触发。完整测试需要受信任的 Windows x64 与本机 AutoCAD 2022 程序集 |
| GitHub 托管 | [build-hosted](../.github/workflows/build-hosted.yml) | 用 Autodesk 引用程序集编译并执行 [SourceContract 和 PureBehavior](HOSTED-TESTS.md)，不含完整 CAD 运行时或桌面交互验收 |

先核实受信任的自托管 runner 注册状态。缺失时按以下清单准备。

- [ ] GitHub 仓库 → Settings → Actions → Runners → New self-hosted runner（选 Windows/x64）
- [ ] 在开发机按引导下载并 `config.cmd` 注册，`svc.cmd` 装成服务（保开机在线）
- [ ] 给 runner 打 `Windows`、`X64` 标签（与工作流 `runs-on` 匹配）
- [ ] 确认 runner 机器装有 AutoCAD 2022 与 dotnet SDK，首跑 `tests.yml` 绿后勾掉

[治理记录](REPOSITORY-GOVERNANCE.md)第 1 节记载 2026-12-15 的 main 保护、必需检查（`build` 和 `semantic-guard`）、squash 合并与紧急恢复步骤。恢复前先核实实际规则集和检查状态。`tests.yml` 保持仅手动
触发，不得让不可信 fork PR 在自托管机器上执行。

## 6. 运营连续性清单

- `tools/publish-release.ps1` 上传需要管理员密码（`$env:UNCAD_ADMIN_PASSWORD`
  或 `-Password`）。密码必须安全异地备份——丢了就无法发新版/轮换最新标记。
- 双 remote 都要有最新推送：
  - `origin` = `https://github.com/sumce/UNCAD.git`
  - `server` = `uncad-deploy:/root/uncad-client.git`
- `pro.key` 是服务端授权数据，**不在安装包内**。安装器强制包内不得携带到期
  信息（`PackageContents.xml` 的 `LicenseExpiresUtc` 必须为空），到期只来自
  pro.key；`release.ps1` 同步校验 `LicenseMode=Online`。
- 发布必须成对提供：`artifacts\Pro\UNCAD-v<版本>.zip` + 同目录的
  `UNCAD-v<版本>.manifest.json` + `artifacts\Pro\evidence\<base>\`（证据
  默认相对清单目录解析）。缺清单直接拒绝。
- 发布审批：`-ApprovedBy` + `-ApprovalRef` 必填（或环境变量
  `UNCAD_RELEASE_APPROVED_BY` / `UNCAD_RELEASE_APPROVAL_REF`）；发布时记录，
  不在构建设备上预填。

### 6.1 正式发布步骤（website 渠道）

下列命令和 6.4 的 3.9.0.2 路径为历史示例。按本次已获批的版本、实际包名和清单填写，不能照抄旧包或把模拟结果记为发布。

```powershell
$env:UNCAD_ADMIN_PASSWORD = '<管理员密码>'
.\tools\publish-release.ps1 -Version 3.9.0.2 `
    -ZipPath artifacts\Pro\UNCAD-Pro-v3.9.0.2.zip `
    -NotesPath docs\releases\RELEASE-3.9.0.md `
    -ExpectedCommit <完整 40 位源 commit> `
    -ApprovedBy <维护者> -ApprovalRef <issue/decision 链接或编号>
```

1. 预检（不联网）：版本/四段标签、commit（`-ExpectedCommit`，缺省取当前 repo
   HEAD）、源树非 dirty、渠道资格、ZIP 名/SHA-256/字节数、bundle 哈希、TRX 与
   PERF/MIGRATION 报告证据、VerifyPackage 结果、`verification=full`、审批。
   任何一项失败不会登录/上传，并追加 `result=rejected` 记录。错误前缀：
   `VERSION_MISMATCH`、`COMMIT_MISMATCH`、`SOURCE_DIRTY`、
   `ARTIFACT_SHA_MISMATCH`、`ARTIFACT_SIZE_MISMATCH`、`EVIDENCE_MISSING`、
   `EVIDENCE_MISMATCH`、`VERIFICATION_NOT_FULL`、`APPROVAL_MISSING`、
   `CHANNEL_NOT_ALLOWED`、`SAME_VERSION_CONFLICT`。
2. 流程：登录 → 分页读取版本列表与当前 latest → 同版本守卫 → 上传（核对
   服务端回传 SHA-256/字节数）→ 启用版本（不切 latest）→ 匿名下载
   `GET /api/releases/{version}/download` 校验 ZIP → 才 `PUT isLatest=true` →
   回读 `/api/releases/latest` 校验版本与 SHA-256。`-NoLatest` 只上传+启用+
   下载校验，不切 latest。
3. 失败安全：上传/下载校验/切换任一步失败，latest 保持原值；若已切换但回读
   失败，脚本尝试回滚到上一个 latest（或撤销本次启用）；回滚仍失败报
   `LATEST_VERIFY_FAILED`，必须人工核对 `/api/releases/latest`。
4. 发布记录（只追加）默认 `artifacts\Pro\publish-history.jsonl`：绑定 manifest
   SHA-256、ZIP SHA-256/字节数、commit/tag、channel、operator、approval、
   `previousLatest`/`latestAfter`/`latestChanged`、`idempotent`、
   `replacedPrevious`、`result`（published/idempotent/replaced/failed/rejected）、
   `phase`、`error`。失败也会记录（best-effort）。

### 6.2 同一已验证产物晋升两个渠道

- 清单 `channels=["website","github-release"]` 表示该产物有资格晋升两个渠道；
  ZIP SHA-256、commit 与版本跨渠道保持不变。
- website：按 6.1 上传；同一 ZIP+manifest 再次发布是幂等重发。
- github-release：**当前 `release.yml` 在 tag 上重新 `-PackageOnly` 构建，产物
  不是本地完整门禁验证的同一 ZIP**。build-once 晋升应把本地完整门禁产出的
  ZIP+manifest 附加到 GitHub Release（例如 `gh release upload v<X.Y.Z>
  artifacts\Pro\UNCAD-v<版本>.zip artifacts\Pro\UNCAD-v<版本>.manifest.json`）
  并核对 `Get-FileHash` 与清单一致；`publish-release.ps1 -Channel
  github-release` 目前只在 `-Simulate` 下模拟晋升（正式模式报
  `CHANNEL_NOT_AUTOMATED`，不联网）。把 `release.yml` 改为复用已验证产物需单独
  修改工作流并审批。
- 3.9.0.2 当时的晋升提案和模拟证据见[治理记录](REPOSITORY-GOVERNANCE.md)。各版本实际发布情况按[状态与历史](PROJECT_CONTEXT.md)核对。

### 6.3 同版本覆盖与历史

- 相同哈希重发：幂等（`result=idempotent`），不改变内容；可用于重新启用/修复
  缺失记录。
- 不同/未知哈希：默认拒绝（`SAME_VERSION_CONFLICT`），已有产物保持不动。只有
  显式 `-AllowReplaceExisting` 才允许覆盖，且覆盖前必须下载并校验旧产物、归档
  到 `history\<version>\<旧SHA>\<zip>`；无法下载/校验旧产物时拒绝覆盖。
  `replacedPrevious`（旧 SHA/字节数/归档路径）写入发布记录。其他版本安装包与
  记录始终保留。
- 注意：服务端 `PUT /api/admin/releases/{id}` 是部分更新（仅更新传入字段），但
  `PUT /api/admin/releases/{version}/package` 会立即改写该版本安装包内容并更新
  SHA；若该版本已是 latest，手工上传会直接改变官网最新内容。不要绕过脚本手工
  上传同版本不同内容。
- GitHub Release 同名资产覆盖同理（模拟模式）：必须 `-AllowReplaceExisting` 且
  先归档旧资产。

### 6.4 本地/staging 模拟与回归测试

```powershell
# 本地模拟（不联网、不需要密码、不发布）：状态与只追加记录在 -SimStateRoot 下
.\tools\publish-release.ps1 -Version 3.9.0.2 `
    -ZipPath artifacts\Pro\UNCAD-Pro-v3.9.0.2.zip `
    -ExpectedCommit <commit> -ApprovedBy <name> -ApprovalRef <ref> `
    -Simulate -SimStateRoot artifacts\sim-server

# 失败注入（仅 -Simulate 可用）：Upload / Enable / Download / Latest / LatestVerify
.\tools\publish-release.ps1 ... -Simulate -SimStateRoot artifacts\sim-server -SimulateFailureAt Download

# 回归测试（Windows PowerShell 5.1 与 PowerShell 7 均须通过）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\test-release-provenance.ps1
pwsh -NoProfile -File scripts\test-release-provenance.ps1
```

模拟复刻服务端语义（上传即创建启用记录、`isLatest` 排他、latest 回读失败时
旧 latest 回退），覆盖：SHA 不匹配、版本/commit 不匹配、证据缺失/跳过/TRX
缺失/package-only、dirty、缺审批、渠道不允许、同版本不同产物拒绝与显式覆盖
归档、幂等重发、`-NoLatest`、Upload/Download/Latest 失败 latest 不变、
LatestVerify 回滚、同一产物晋升 website+github-release。staging（真实服务端
staging URL + 管理员密码）复用 6.1 命令并 `-BaseUrl <staging>`；该历史演练未在真实 staging 运行。

### 6.5 失败/回滚处置

- 预检失败：按错误前缀修复（6.1），不产生任何服务端变更。
- 上传/启用/下载校验失败：latest 未变；核对服务端版本列表该版本
  `isLatest=false`，修复后重试。若同版本此前已是 latest，脚本拒绝静默覆盖；
  需要人工确认旧内容/回滚。
- 切换后回读失败：脚本已尝试回滚；若仍失败，立即人工核对
  `/api/releases/latest` 并记录到 issue。
- 记录与现场：`artifacts\Pro\publish-history.jsonl`、`evidence\<base>\`、
  `history\<version>\<旧SHA>\`。不得删除/覆盖历史安装包。

## 7. 版本规则速记（D-032，四段式）

结合 [D-064](DECISIONS.md) 判断是否需要推进产品版本。

| 场景 | 动什么 | 命令 |
| --- | --- | --- |
| 加功能 | 前三段 `X.Y.Z` +1、第四段归 0；新 tag `v<X.Y.Z>`、新 `docs/RELEASE-X.Y.Z.md`、VersionChangeLog 条目 | `.\scripts\Bump-Version.ps1 -Kind Feature -Label X.Y.Z` |
| 修复、构建脚本、发布门禁测试等（含混合变更） | 第四段 +1，复用功能版本页及标签。GitHub 发布锚点见 1.1 | `.\scripts\Bump-Version.ps1 -Kind Patch` |
| 纯文档（D-064） | 不改产品版本，不建包、不打标签，随下次发行交付 | 无需推进版本 |

两种推进操作都会同步 `src/UNCAD.Version.props`（主程序集与 BatchPlot 共用）与
`PackageContents.xml`（AppVersion）；Feature 同步 ProductMetadata，发布模板默认为未验证。`installer.ps1` 要求 DLL FileVersion 与
AppVersion 完全相等（`-dev` 版按前三段比对），所以版本号永远用脚本改，不手改。

### 版本推进预检与恢复

- `scripts/Bump-Version.ps1 -Kind Verify` 检查当前稳定版本；`-Kind Patch -WhatIf` 或 `-Kind Feature -Label X.Y.Z -WhatIf` 只预览，不写源文件。
- 同一 checkout 的脚本通过互斥锁拒绝并发；不要在推进期间手工修改版本文件或运行发布。上游 LA 版本独立记录于 `vendor/la-batchplot/README.md`。
- 普通写入失败回滚原字节；跨文件操作不是文件系统原子事务，进程强制退出或恢复失败可能留下根目录 `.uncad-version-transaction`。先停止构建/发布，按每个 `N.path` 对应路径检查 `N.original` 与当前文件；保留外部修改，人工恢复确认后才移走该目录并执行 Verify。无 original 的新文件仅在确认属于本次事务时删除。不要提交该目录。
- 仅真实运行测试/发布门禁后填写验证结果；本脚本不会运行测试或创建 tag。

同一四段版本的产物由
manifest/发布记录精确区分，同版本不同构建不得静默覆盖。
