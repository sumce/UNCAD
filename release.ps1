[CmdletBinding()]
param(
    [string]$Suffix = "",
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [switch]$NoRestore,
    # 性能冒烟门禁默认执行；只有紧急发布才允许用 -SkipPerf 显式跳过。
    [switch]$SkipPerf,
    # 图框迁移自检门禁默认执行；只有紧急发布才允许用 -SkipMigration 显式跳过。
    [switch]$SkipMigration,
    # 开发版通道（D-039）：跳过"发布页 + git tag"两道正式版门禁，用于真机验收
    # 装机包；测试/性能/迁移门禁照常执行。正式发布禁止携带 -Dev。
    [switch]$Dev,
    # GitHub Actions 托管打包：用 Autodesk NuGet 引用程序集编译，跳过需要
    # AutoCAD 运行时/accoreconsole 的测试、性能与迁移门禁。只生成候选。
    [switch]$PackageOnly,
    # #36：发布清单里的操作者（默认 UNCAD_OPERATOR 或 git config user.name）。
    [string]$Operator = "",
    # 紧急跳过 PERF/MIGRATION 时写入清单证据的原因；-Skip* 产物默认不可发布。
    [string]$SkipPerfReason = "",
    [string]$SkipMigrationReason = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $root "scripts\release-provenance.ps1")
if ($Configuration -ne "Release") { throw "Only the unified UNCAD Release configuration is supported." }
if ($PackageOnly -and $NoBuild) {
    throw "-PackageOnly requires a build; do not combine it with -NoBuild."
}
if ($PackageOnly) {
    Write-Warning "PackageOnly: full tests, PERF_SMOKE and MIGRATION_SELFTEST are skipped; build uses Autodesk NuGet reference assemblies. Candidate only; this does not establish runtime acceptance."
}
$productName = "UNCAD"
# Reject drift or an interrupted stable version update before building.
if (-not $Dev) { & (Join-Path $root "scripts\Bump-Version.ps1") -Kind Verify }
$bundle = Join-Path $root "bundle\UNCAD.bundle"

function Assert-FileMatches {
    param([string]$Expected, [string]$Actual, [string]$Label)
    if (-not (Test-Path $Expected -PathType Leaf)) { throw "Build output is missing: $Label" }
    if (-not (Test-Path $Actual -PathType Leaf)) { throw "Bundle file is missing: $Label" }
    if ((Get-FileHash -LiteralPath $Expected -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath $Actual -Algorithm SHA256).Hash) {
        throw "Bundle file does not match the verified build output: $Label"
    }
}

function Assert-TreeMatches {
    param([string]$ExpectedRoot, [string]$ActualRoot, [string]$Label,
        [string]$Filter = "*", [switch]$NoRecurse)
    if (-not (Test-Path $ExpectedRoot -PathType Container)) { throw "Build output folder is missing: $Label" }
    if (-not (Test-Path $ActualRoot -PathType Container)) { throw "Bundle folder is missing: $Label" }
    # -NoRecurse：只比较 bundle 根目录负载。构建输出会带 PdfSharp 语言卫星程序集
    # （de\*.resources.dll）和 NuGet 的 runtimes 原生副本；它们不是插件负载，
    # 顶层 DLL 集合必须与 bundle 完全一致（D-062 起的批量打印依赖同样按此口径）。
    $expectedFiles = @(if ($NoRecurse) {
            Get-ChildItem -LiteralPath $ExpectedRoot -File -Filter $Filter
        } else {
            Get-ChildItem -LiteralPath $ExpectedRoot -File -Recurse -Filter $Filter
        })
    $actualFiles = @(if ($NoRecurse) {
            Get-ChildItem -LiteralPath $ActualRoot -File -Filter $Filter
        } else {
            Get-ChildItem -LiteralPath $ActualRoot -File -Recurse -Filter $Filter
        })
    if ($expectedFiles.Count -ne $actualFiles.Count) {
        throw "Bundle folder file count mismatch: $Label"
    }
    foreach ($sourceFile in $expectedFiles) {
        $relative = $sourceFile.FullName.Substring($ExpectedRoot.Length).TrimStart([IO.Path]::DirectorySeparatorChar)
        Assert-FileMatches $sourceFile.FullName (Join-Path $ActualRoot $relative) (Join-Path $Label $relative)
    }
}

$initialCommit = & git -C $root rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve build source.' }
$initialStatus = @(& git -C $root status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'Cannot verify build source.' }

if (-not $NoBuild) {
    $buildArgs = @{ Configuration = $Configuration }
    if ($NoRestore) { $buildArgs.NoRestore = $true }
    if ($PackageOnly) { $buildArgs.UseAutoCadNuGet = $true }
    & (Join-Path $root "build.ps1") @buildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# 即使显式跳过构建，也禁止针对旧输出运行测试或打包。
$buildOutput = Join-Path $root ("src\UNCAD\bin\" + $Configuration + "\net48\UNCAD.dll")
$bundleModule = Join-Path $bundle "UNCAD.dll"
$buildFrameTemplate = Join-Path (Split-Path -Parent $buildOutput) "Resources\XFrameTemplate.dwg"
$bundleFrameTemplate = Join-Path $bundle "Resources\XFrameTemplate.dwg"
if (-not (Test-Path $buildOutput -PathType Leaf)) { throw "Build output is missing: $buildOutput" }
if ($NoBuild) {
    $sourceInputs = @(Get-ChildItem (Join-Path $root "src") -Recurse -File |
        Where-Object { $_.Extension -in @(".cs", ".csproj", ".props", ".tsv", ".svg", ".xlsx", ".dwg", ".html", ".css", ".js", ".txt") })
    $sourceInputs += @(Get-Item (Join-Path $root "BOQ_Template.xlsx"))
    # Scripts and manifests affect the package without touching UNCAD.dll;
    # their staleness must also reject a -NoBuild shortcut.
    $sourceInputs += @(Get-ChildItem $root -File |
        Where-Object { $_.Extension -in @(".ps1", ".xml") })
    $sourceInputs += @(Get-ChildItem (Join-Path $root "bundle") -Recurse -File |
        Where-Object { $_.Extension -in @(".xml", ".ps1") })
    $newerInput = $sourceInputs |
        Where-Object { $_.LastWriteTimeUtc -gt (Get-Item $buildOutput).LastWriteTimeUtc } |
        Select-Object -First 1
    if ($newerInput) { throw "-NoBuild rejected: source is newer than UNCAD.dll ($($newerInput.FullName))." }
}
if (-not (Test-Path $bundleModule -PathType Leaf) -or
    (Get-FileHash $buildOutput -Algorithm SHA256).Hash -ne
    (Get-FileHash $bundleModule -Algorithm SHA256).Hash) {
    throw "Bundle UNCAD.dll does not match the verified build output. Run release.ps1 without -NoBuild."
}
Assert-FileMatches $buildFrameTemplate $bundleFrameTemplate "Resources\XFrameTemplate.dwg"
Assert-TreeMatches (Split-Path -Parent $buildOutput) $bundle "DLL payload" "*.dll" -NoRecurse
# 3.8.0.5：U1U 3D 预览页随包发布（WebView2 + three.js，本地虚拟主机）。
# 独立进程 WebV（UNCAD.Preview.exe）仍然退役，不入包。
Assert-TreeMatches (Join-Path (Split-Path -Parent $buildOutput) "Web") (Join-Path $bundle "Web") "U1U preview page"

# #36: read the bundle version before the gates so the test/gate evidence can
# be collected under a run-scoped directory and referenced by the manifest that
# release.ps1 emits next to the verified ZIP.
[xml]$manifest = Get-Content (Join-Path $bundle "PackageContents.xml") -Raw -Encoding UTF8
$package = $manifest.ApplicationPackage
$version = [string]$package.AppVersion
$baseName = "UNCAD-v" + $version
if (-not [string]::IsNullOrWhiteSpace($Suffix)) { $baseName += "-" + $Suffix.Trim("-") }
$artifacts = Join-Path $root "artifacts\Pro"
$manifestPath = Join-Path $artifacts ($baseName + ".manifest.json")
$evidenceRelative = "evidence/" + $baseName
$evidencePending = Join-Path $artifacts ("evidence\.pending-" + $baseName + "-" + [Guid]::NewGuid().ToString('N'))
$evidenceFinal = Join-Path $artifacts ("evidence\" + $baseName)

if (-not $PackageOnly) {
    New-Item -ItemType Directory -Path $evidencePending -Force | Out-Null
    $trxDir = Join-Path $evidencePending "trx"
    New-Item -ItemType Directory -Path $trxDir -Force | Out-Null
    $testArgs = @("test", "$root\UNCAD.slnx", "-c", $Configuration)
    # build.ps1 already built the solution; avoid a second timestamped DLL build.
    $testArgs += "--no-build"
    if ($NoRestore) { $testArgs += "--no-restore" }
    # #36: the real TRX counters become part of the release evidence.
    $testArgs += @("--results-directory", $trxDir, "--logger", "trx")
    & dotnet $testArgs
    if ($LASTEXITCODE -ne 0) { throw "Release tests failed." }
    $testEvidence = Get-ReleaseTrxEvidence -TrxDirectory $trxDir -RelativeDirectory ($evidenceRelative + "/trx")
    if ($testEvidence.total -le 0 -or $testEvidence.failed -ne 0 -or $testEvidence.skipped -ne 0 -or
        $testEvidence.executed -ne $testEvidence.total -or $testEvidence.passed -ne $testEvidence.total) {
        throw ("Release test evidence is not a clean pass: total={0} executed={1} passed={2} failed={3} skipped={4}." -f `
            $testEvidence.total, $testEvidence.executed, $testEvidence.passed, $testEvidence.failed, $testEvidence.skipped)
    }
    Write-Host ("Test evidence: total={0} executed={1} passed={2} failed={3} skipped={4} TRX={5}" -f `
        $testEvidence.total, $testEvidence.executed, $testEvidence.passed, $testEvidence.failed,
        $testEvidence.skipped, @($testEvidence.trx).Count)
}

# 性能冒烟门禁（accoreconsole 真机）：在程序化生成的大图（36 图框 + 3600 线 +
# 统计文字）上，计时批量 U1U 的两条历史热点读路径——整图 FrameRegionCollector
# 收集与按图框统计文字求和。背景：2.9.0 的 O(N²) 全图扫描曾造成单帧 8.7 秒、
# 一天连发五个性能补丁；不设命令级基准，这类回归只能到客户机器上才暴露。
# 超预算时 run.ps1 会抛错终止发布，各阶段耗时明细见其输出与 %UNCAD_PERF_SMOKE_REPORT%。
$perfEvidence = [ordered]@{ status = "skipped"; command = ""; reason = "" }
if (-not $SkipPerf -and -not $PackageOnly) {
    $perfDrawing = Join-Path (Split-Path -Parent $buildOutput) "Resources\XFrameTemplate.dwg"
    $perfReportPath = Join-Path $evidencePending "perf-smoke-report.txt"
    $previousPerfReport = $env:UNCAD_PERF_SMOKE_REPORT
    $env:UNCAD_PERF_SMOKE_REPORT = $perfReportPath
    try {
        & (Join-Path $root "tests\UNCAD.CadIntegration\run.ps1") `
            -Command UNCAD_PERF_SMOKE -InputDrawing $perfDrawing
        $perfExit = $LASTEXITCODE
    } finally {
        if ($null -eq $previousPerfReport) { Remove-Item Env:\UNCAD_PERF_SMOKE_REPORT -ErrorAction SilentlyContinue }
        else { $env:UNCAD_PERF_SMOKE_REPORT = $previousPerfReport }
    }
    if ($perfExit -ne 0) {
        throw "Release performance smoke gate failed. 各阶段耗时明细见上方输出；修复后重试，紧急发布可用 -SkipPerf 跳过（须在发布记录中注明原因）。"
    }
    if (-not (Test-Path -LiteralPath $perfReportPath -PathType Leaf)) {
        throw "Release performance smoke evidence is missing: report not produced at $perfReportPath."
    }
    $perfEvidence = [ordered]@{
        status = "passed"
        command = "tests/UNCAD.CadIntegration/run.ps1 -Command UNCAD_PERF_SMOKE -InputDrawing src/UNCAD/bin/$Configuration/net48/Resources/XFrameTemplate.dwg"
        report = (Get-ReleaseFileEvidence -Path $perfReportPath -RelativePath ($evidenceRelative + "/perf-smoke-report.txt"))
    }
} elseif ($PackageOnly) {
    $perfEvidence["reason"] = "package-only build: AutoCAD runtime gates skipped by -PackageOnly"
} else {
    if ([string]::IsNullOrWhiteSpace($SkipPerfReason)) { $perfEvidence["reason"] = "unspecified (-SkipPerf)" }
    else { $perfEvidence["reason"] = $SkipPerfReason }
}

# 图框迁移自检门禁（accoreconsole 真机）：在程序化构造的"老图"（四代图框
# frame/frame_20260812/xframe/xframe_v2 + 旧式内嵌 FRAMEINFO_JSON v1 扁平 JSON +
# BRIDGE_FRAME_INFO/CONDUIT_INFO + D-027 行高的 BOQ 表）上，按 U1F/U1U 首次写入的
# 同一迁移链断言：四代图框全部识别、旧内嵌 JSON 迁到独立 frameinfo_json 块且身份
# （机台ID/替代型号/历史）不丢、迁移不改用户表格行列尺寸、新定义没有的旧属性被移除。
# 背景：AGENTS.md 硬约束「Old frames and xframe frames remain readable. Migration
# must not resize a user's existing table, row, or column」此前只有单测字符串断言；
# 任何 XFrameMigrationService/FrameInfoJsonBlockWriter/模板 DWG 的回归都会在这里
# 被真机拦截。断言明细见 run.ps1 输出与 %UNCAD_MIGRATION_SELFTEST_REPORT%。
$migrationEvidence = [ordered]@{ status = "skipped"; command = ""; reason = "" }
if (-not $SkipMigration -and -not $PackageOnly) {
    $migrationDrawing = Join-Path (Split-Path -Parent $buildOutput) "Resources\XFrameTemplate.dwg"
    $migrationReportPath = Join-Path $evidencePending "migration-selftest-report.txt"
    $previousMigrationReport = $env:UNCAD_MIGRATION_SELFTEST_REPORT
    $env:UNCAD_MIGRATION_SELFTEST_REPORT = $migrationReportPath
    try {
        & (Join-Path $root "tests\UNCAD.CadIntegration\run.ps1") `
            -Command UNCAD_MIGRATION_SELFTEST -InputDrawing $migrationDrawing
        $migrationExit = $LASTEXITCODE
    } finally {
        if ($null -eq $previousMigrationReport) { Remove-Item Env:\UNCAD_MIGRATION_SELFTEST_REPORT -ErrorAction SilentlyContinue }
        else { $env:UNCAD_MIGRATION_SELFTEST_REPORT = $previousMigrationReport }
    }
    if ($migrationExit -ne 0) {
        throw "Release frame-migration self-test gate failed. 断言明细见上方输出与 %UNCAD_MIGRATION_SELFTEST_REPORT%；修复后重试，紧急发布可用 -SkipMigration 跳过（须在发布记录中注明原因）。"
    }
    if (-not (Test-Path -LiteralPath $migrationReportPath -PathType Leaf)) {
        throw "Release frame-migration self-test evidence is missing: report not produced at $migrationReportPath."
    }
    $migrationEvidence = [ordered]@{
        status = "passed"
        command = "tests/UNCAD.CadIntegration/run.ps1 -Command UNCAD_MIGRATION_SELFTEST -InputDrawing src/UNCAD/bin/$Configuration/net48/Resources/XFrameTemplate.dwg"
        report = (Get-ReleaseFileEvidence -Path $migrationReportPath -RelativePath ($evidenceRelative + "/migration-selftest-report.txt"))
    }
} elseif ($PackageOnly) {
    $migrationEvidence["reason"] = "package-only build: AutoCAD runtime gates skipped by -PackageOnly"
} else {
    if ([string]::IsNullOrWhiteSpace($SkipMigrationReason)) { $migrationEvidence["reason"] = "unspecified (-SkipMigration)" }
    else { $migrationEvidence["reason"] = $SkipMigrationReason }
}

$verifyPackageEvidence = [ordered]@{
    status = "pending"; bundle = "not-run"; staging = "not-run"; skipAutoCadCheck = [bool]$PackageOnly
}
$verifyArgs = @{ Mode = "VerifyPackage" }
if ($PackageOnly) { $verifyArgs.SkipAutoCadCheck = $true }
& (Join-Path $root "installer.ps1") @verifyArgs
if ($LASTEXITCODE -ne 0) { throw "Release package validation failed." }
$verifyPackageEvidence["bundle"] = "passed"

if (-not $Dev) {
    foreach ($module in @("UNCAD.dll", "UNCAD.BatchPlot.dll")) {
        $modulePath = Join-Path $bundle $module
        $assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($modulePath).Version.ToString()
        $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($modulePath).FileVersion
        if ($assemblyVersion -ne $version -or $fileVersion -ne $version) {
            throw "Bundle version mismatch: $module (assembly $assemblyVersion, file $fileVersion, expected $version)."
        }
    }
}
if ([string]$package.Name -ne $productName -or
    [string]$package.LicenseMode -ne "Online" -or
    -not [string]::IsNullOrWhiteSpace([string]$package.LicenseExpiresUtc)) {
    throw "Unified UNCAD package metadata is inconsistent."
}
# D-010: the user-facing version label must agree with the bundle manifest and
# its release note. The assembly, the change log, and the test suite enforce
# their own halves of the contract; this is the join release.ps1 owns, so a
# single edited source cannot ship a package whose reported version drifts from
# the running application.
$metadataSource = Join-Path $root "src\UNCAD\Infra\ProductMetadata.cs"
$labelMatch = [regex]::Match(
    (Get-Content -LiteralPath $metadataSource -Raw -Encoding UTF8),
    'VersionLabel\s*=\s*"([^"]+)"')
if (-not $labelMatch.Success) {
    throw "ProductMetadata.VersionLabel was not found in $metadataSource."
}
$versionLabel = $labelMatch.Groups[1].Value
# D-032：前三段必须等于 VersionLabel；第四位是"同版本内的补丁号"，不加功能时递增。
if ($version -ne $versionLabel -and -not $version.StartsWith($versionLabel + ".")) {
    throw "Release version mismatch: ProductMetadata.VersionLabel='$versionLabel' does not agree with PackageContents.xml AppVersion='$version'."
}
# D-039：开发版不出正式发布页、不打 tag——tag 断档门禁只约束正式版；
# 验收装机包由 -Dev 出，正式版发布时禁止 -Dev（见下方 throw）。
if ($versionLabel -like "*-dev") {
    if (-not $Dev) {
        throw "VersionLabel '$versionLabel' is a development version; use -Dev for acceptance builds, or strip '-dev' for a stable release (D-039)."
    }
} elseif ($Dev) {
    throw "-Dev is only allowed for development versions (X.Y.Z-dev). Stable releases must not use -Dev (D-039)."
}
$releaseNote = Join-Path $root ("docs\RELEASE-" + $versionLabel + ".md")
if (-not $Dev) {
    if (-not (Test-Path $releaseNote -PathType Leaf)) {
        throw "Release note document is missing: docs\RELEASE-$versionLabel.md (see docs/RELEASE-RUNBOOK.md)."
    }
    if ([IO.File]::ReadAllText($releaseNote).Trim().Length -eq 0) {
        throw "Release note document is empty: docs\RELEASE-$versionLabel.md"
    }
}
# 标签门禁:发布的版本必须有一个指向本线的 tag。没有门禁时标签会静默断档
# (曾一直停在 v2.1.6)。要求 tag 是 HEAD 的祖先而不是 HEAD 本身,是为了允许
# 在发布提交之后再追加不改变产物的提交(例如文档或仓库卫生)。
$versionTag = "v" + $versionLabel
if (-not $Dev) {
    if (-not (git -C $root rev-parse -q --verify "refs/tags/$versionTag" 2>$null)) {
        throw "Release tag '$versionTag' does not exist. Tag the release commit first, for example: git tag -a $versionTag -m 'UNCAD $versionLabel'"
    }
    & git -C $root merge-base --is-ancestor "$versionTag^{commit}" HEAD 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "Release tag '$versionTag' does not point at an ancestor of HEAD; it belongs to another line of history."
    }
}
$stage = Join-Path $artifacts $baseName
$archive = Join-Path $artifacts ($baseName + ".zip")
$distributionFiles = @(
    "setup.bat", "installer.ps1", "install-user.bat", "install-all.bat",
    "verify-install.bat", "uninstall.bat", "uninstall-all.bat", "README.md", "快速上手.html"
)
foreach ($file in $distributionFiles) {
    if (-not (Test-Path (Join-Path $root $file) -PathType Leaf)) { throw "Distribution file is missing: $file" }
}
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $archive) { Remove-Item $archive -Force }
New-Item (Join-Path $stage "bundle") -ItemType Directory -Force | Out-Null
Copy-Item $bundle (Join-Path $stage "bundle\UNCAD.bundle") -Recurse -Force
Copy-Item ($distributionFiles | ForEach-Object { Join-Path $root $_ }) $stage -Force
# Keep the offline guide outside the loadable bundle. Ship only its illustrations
# and the README artwork, never the development tree or sample drawings.
$guideAssets = @("workbench.png", "trace.png", "search-list.png", "uncad-brand.svg", "uncad-brand-dark.svg")
$imageFolder = Join-Path $stage "docs\assets"
New-Item -ItemType Directory -Path $imageFolder -Force | Out-Null
foreach ($imageFile in $guideAssets) {
    Copy-Item -LiteralPath (Join-Path $root "docs\assets\$imageFile") -Destination $imageFolder
}
if (!$Dev) {
    Copy-Item -LiteralPath $releaseNote -Destination (Join-Path $stage "docs")
}

& (Join-Path $stage "installer.ps1") @verifyArgs
if ($LASTEXITCODE -ne 0) { throw "Unified UNCAD package validation failed." }
$verifyPackageEvidence["staging"] = "passed"
$verifyPackageEvidence["status"] = "passed"

Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $archive -CompressionLevel Optimal
Remove-Item $stage -Recurse -Force
$hash = (Get-FileHash $archive -Algorithm SHA256).Hash
$archiveSha = $hash.ToLowerInvariant()
$archiveBytes = [int64](Get-Item -LiteralPath $archive).Length

# ---- #36: build-once provenance manifest next to the verified ZIP ----
# The evidence written during the gates (TRX, PERF/MIGRATION reports) moves to
# its final directory only once every gate has passed; a failed run never
# overwrites the previous evidence/manifest pair for this version.
if (Test-Path -LiteralPath $evidencePending -PathType Container) {
    if (Test-Path -LiteralPath $evidenceFinal -PathType Container) {
        Remove-Item -LiteralPath $evidenceFinal -Recurse -Force
    }
    $evidenceParent = Split-Path -Parent $evidenceFinal
    if (-not (Test-Path -LiteralPath $evidenceParent -PathType Container)) {
        New-Item -ItemType Directory -Path $evidenceParent -Force | Out-Null
    }
    Move-Item -LiteralPath $evidencePending -Destination $evidenceFinal
}

$previousEap = $ErrorActionPreference
$ErrorActionPreference = "Continue"
try {
    $commitLines = @(& git -C $root rev-parse HEAD 2>$null)
    $commitExit = $LASTEXITCODE
    $branchLines = @(& git -C $root rev-parse --abbrev-ref HEAD 2>$null)
    $statusLines = @(& git -C $root status --porcelain 2>$null)
    $statusExit = $LASTEXITCODE
    $tagLines = @()
    if (-not $Dev -and -not [string]::IsNullOrWhiteSpace($versionTag)) {
        $tagLines = @(& git -C $root rev-parse --verify "refs/tags/$versionTag^{commit}" 2>$null)
    }
    $dotnetVersionLines = @(& dotnet --version 2>$null)
    # Force English output so the recorded MSBuild string is not console-codepage mojibake.
    $previousUiLanguage = $env:DOTNET_CLI_UI_LANGUAGE
    $env:DOTNET_CLI_UI_LANGUAGE = "en"
    try {
        $msbuildLines = @(& dotnet msbuild -version 2>$null)
    } finally {
        if ($null -eq $previousUiLanguage) { Remove-Item Env:\DOTNET_CLI_UI_LANGUAGE -ErrorAction SilentlyContinue }
        else { $env:DOTNET_CLI_UI_LANGUAGE = $previousUiLanguage }
    }
    $gitConfigNameLines = @(Get-ReleaseGitUserName -Root $root)
} finally {
    $ErrorActionPreference = $previousEap
}
if ($statusExit -ne 0 -or $commitExit -ne 0 -or $commitLines.Count -eq 0 -or [string]::IsNullOrWhiteSpace([string]$commitLines[0])) {
    throw "Release provenance requires a git checkout: cannot resolve HEAD."
}
$sourceCommit = ([string]$commitLines[0]).Trim()
$sourceBranch = "HEAD"
if ($branchLines.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace([string]$branchLines[0])) {
    $sourceBranch = ([string]$branchLines[0]).Trim()
}
$dirtyPaths = @($statusLines | ForEach-Object { ([string]$_).TrimEnd() } |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
$tagName = $null
$tagCommit = $null
if (-not $Dev) {
    $tagName = $versionTag
    if ($tagLines.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace([string]$tagLines[0])) {
        $tagCommit = ([string]$tagLines[0]).Trim()
    }
}
$dotnetVersion = ""
if ($dotnetVersionLines.Count -gt 0) { $dotnetVersion = ([string]$dotnetVersionLines[0]).Trim() }
$msbuildVersion = ""
foreach ($line in $msbuildLines) {
    $text = ([string]$line).Trim()
    if ($text -match "MSBuild") { $msbuildVersion = $text; break }
    if ([string]::IsNullOrWhiteSpace($msbuildVersion) -and $text -ne "") { $msbuildVersion = $text }
}
$operatorName = $Operator
$operatorSource = "param"
if ([string]::IsNullOrWhiteSpace($operatorName)) {
    if (-not [string]::IsNullOrWhiteSpace($env:UNCAD_OPERATOR)) {
        $operatorName = $env:UNCAD_OPERATOR
        $operatorSource = "env:UNCAD_OPERATOR"
    } elseif ($gitConfigNameLines.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace([string]$gitConfigNameLines[0])) {
        $operatorName = ([string]$gitConfigNameLines[0]).Trim()
        $operatorSource = "git-config"
    } elseif (-not [string]::IsNullOrWhiteSpace($env:USERNAME)) {
        $operatorName = $env:USERNAME
        $operatorSource = "username"
    } else {
        $operatorName = "unknown"
        $operatorSource = "unknown"
    }
}
$manifestChannel = "stable"
if ($Dev) { $manifestChannel = "dev" }
elseif ($PackageOnly) { $manifestChannel = "package-only-ci" }
$manifestChannels = @()
if ($sourceCommit -ne $initialCommit) { throw 'Source changed during assembly.' }
# Timestamp heuristics alone cannot bind -NoBuild binaries to a commit.
if ($manifestChannel -eq "stable" -and -not $SkipPerf -and -not $SkipMigration -and
    -not $NoBuild -and !$initialStatus.Count -and !$dirtyPaths.Count -and $tagCommit) {
    $manifestChannels = @("website", "github-release")
}
if ($PackageOnly) {
    $testsEvidence = [ordered]@{
        status = "not-run"; command = "(skipped: -PackageOnly)"
        total = 0; executed = 0; passed = 0; failed = 0; skipped = 0; trx = @()
    }
    $verification = "package-only"
    $buildMode = "package-only-ci"
    $autoCadReferences = "nuget"
} else {
    $testCommand = "dotnet test UNCAD.slnx -c $Configuration --no-build"
    if ($NoRestore) { $testCommand += " --no-restore" }
    $testsEvidence = [ordered]@{
        status = "passed"; command = $testCommand
        total = [int]$testEvidence.total; executed = [int]$testEvidence.executed
        passed = [int]$testEvidence.passed; failed = [int]$testEvidence.failed
        skipped = [int]$testEvidence.skipped; trx = @($testEvidence.trx)
    }
    $verification = if ($SkipPerf -or $SkipMigration) { "partial" } else { "full" }
    $buildMode = "local"
    $autoCadReferences = "local"
}
$checksumsPath = Join-Path $bundle "checksums.sha256"
if (-not (Test-Path -LiteralPath $checksumsPath -PathType Leaf)) {
    throw "Bundle checksums file is missing: $checksumsPath"
}
$sourceEvidence = [ordered]@{
    commit = $sourceCommit
    branch = $sourceBranch
    dirty = [bool]($dirtyPaths.Count -gt 0)
    dirtyCount = [int]$dirtyPaths.Count
    dirtyPaths = @($dirtyPaths | Select-Object -First 50)
    tag = $tagName
    tagCommit = $tagCommit
}
$artifactEvidence = [ordered]@{
    fileName = [IO.Path]::GetFileName($archive)
    sha256 = $archiveSha
    bytes = $archiveBytes
}
$bundleEvidence = [ordered]@{
    checksumsSha256 = (Get-ReleaseSha256Hex -Path $checksumsPath)
    dllSha256 = (Get-ReleaseSha256Hex -Path $bundleModule)
}
$toolchainEvidence = [ordered]@{
    dotnetSdk = $dotnetVersion
    msbuildVersion = $msbuildVersion
    os = [System.Environment]::OSVersion.VersionString
    powershell = $PSVersionTable.PSVersion.ToString()
    configuration = $Configuration
    buildMode = $buildMode
    autoCadReferences = $autoCadReferences
}
$evidenceSection = [ordered]@{
    verification = $verification
    tests = $testsEvidence
    gates = [ordered]@{
        perfSmoke = $perfEvidence
        migrationSelftest = $migrationEvidence
        verifyPackage = $verifyPackageEvidence
    }
}
$releaseManifest = New-ReleaseManifest `
    -Version $version -VersionLabel $versionLabel -Suffix $Suffix `
    -Channel $manifestChannel -Channels $manifestChannels `
    -Source $sourceEvidence -Artifact $artifactEvidence -Bundle $bundleEvidence `
    -Toolchain $toolchainEvidence -Evidence $evidenceSection `
    -Operator $operatorName -OperatorSource $operatorSource
Write-ReleaseManifestFile -Path $manifestPath -Manifest $releaseManifest
$manifestSha = Get-ReleaseSha256Hex -Path $manifestPath

Write-Host "UNCAD release archive: $archive" -ForegroundColor Green
Write-Host "Customer and expiry metadata are supplied by pro.key." -ForegroundColor Cyan
Write-Host "SHA-256: $hash" -ForegroundColor Green
Write-Host "Installer files: $($distributionFiles.Count)" -ForegroundColor Cyan
Write-Host "Release manifest: $manifestPath" -ForegroundColor Green
Write-Host "Manifest SHA-256: $manifestSha" -ForegroundColor Green
Write-Host ("Provenance: commit={0} dirty={1} channel={2} channels=[{3}] verification={4} tests={5}/{6}" -f `
        $sourceCommit, $sourceEvidence["dirty"], $manifestChannel, ($manifestChannels -join ","), `
        $verification, $testsEvidence["passed"], $testsEvidence["total"]) -ForegroundColor Cyan
if ($sourceEvidence["dirty"]) {
    Write-Warning "Working tree was dirty when this artifact was built; source.dirty=true is recorded and publish-release.ps1 will refuse to publish it."
}
