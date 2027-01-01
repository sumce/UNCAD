# #36 regression checks for the build-once / promote-same-artifact provenance.
#
# No Pester dependency; runs on Windows PowerShell 5.1 and PowerShell 7.
# Uses only local simulation (-Simulate): no network, no admin password, no
# publication, no tags. Each scenario runs tools\publish-release.ps1 in a child
# process of the same PowerShell host so exit codes and output are real.
#
# Usage:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\test-release-provenance.ps1
#   pwsh -NoProfile -File scripts\test-release-provenance.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\release-provenance.ps1')
$script:PublishScript = Join-Path $root 'tools\publish-release.ps1'
$script:HostExe = (Get-Process -Id $PID).Path
$script:CheckCount = 0
$script:Workspace = Join-Path (Join-Path $root 'tmp') ('release-provenance-test\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$commitOk = '1111111111111111111111111111111111111111'
$commitOther = '2222222222222222222222222222222222222222'
$approvedBy = 'test-maintainer'
$approvalRef = 'test:issue#36'

$previousEnv = @{}
foreach ($name in @('UNCAD_OPERATOR', 'UNCAD_RELEASE_APPROVED_BY', 'UNCAD_RELEASE_APPROVAL_REF', 'UNCAD_ADMIN_PASSWORD')) {
    $previousEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $null, 'Process')
}

function Write-Check([string]$Message) {
    $script:CheckCount++
    Write-Host ("  ok: " + $Message)
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "ASSERT FAILED: $Message" }
    Write-Check $Message
}

function Assert-Equal($Expected, $Actual, [string]$Message) {
    if ([string]$Expected -cne [string]$Actual) {
        throw "ASSERT FAILED: $Message (expected '$Expected', got '$Actual')"
    }
    Write-Check $Message
}

function Assert-Contains([string]$Text, [string]$Needle, [string]$Message) {
    if ($Text.IndexOf($Needle, [StringComparison]::Ordinal) -lt 0) {
        throw "ASSERT FAILED: $Message (output did not contain '$Needle')`n--- output ---`n$Text`n--------------"
    }
    Write-Check $Message
}

function New-CaseDirectory([string]$Name) {
    $caseDir = Join-Path $script:Workspace $Name
    $fixtureRoot = Join-Path $caseDir 'fixture'
    $stateRoot = Join-Path $caseDir 'state'
    New-Item -ItemType Directory -Path $fixtureRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $stateRoot -Force | Out-Null
    return @{ FixtureRoot = $fixtureRoot; StateRoot = $stateRoot }
}

function New-ReleaseFixture {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [string]$Version = '3.9.0.2',
        [string]$Tag = 'v3.9.0',
        [string]$Commit = '1111111111111111111111111111111111111111',
        [string]$Payload = 'default',
        [int]$TotalTests = 1
    )
    $base = "UNCAD-Pro-v$Version"
    $zipPath = Join-Path $Root ($base + '.zip')
    $evidenceDir = Join-Path (Join-Path $Root 'evidence') $base
    $trxDir = Join-Path $evidenceDir 'trx'
    New-Item -ItemType Directory -Path $trxDir -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression
    $utf8 = New-Object Text.UTF8Encoding($false)
    $payloadFiles = [ordered]@{
        'UNCAD.dll' = "test plugin $Version [$Payload]"
        'UNCAD.BatchPlot.dll' = 'test plotting module'
        'PackageContents.xml' = "<ApplicationPackage AppVersion='$Version'/>"
    }
    $payloadFiles['checksums.sha256'] = (($payloadFiles.Keys | ForEach-Object {
        (Get-ReleaseBytesSha256Hex ($utf8.GetBytes($payloadFiles[$_]))) + '  ' + $_
    }) -join "`r`n")
    $archive = [IO.Compression.ZipArchive]::new([IO.File]::Create($zipPath), [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($key in $payloadFiles.Keys) {
            $writer = [IO.StreamWriter]::new($archive.CreateEntry("bundle/UNCAD.bundle/$key").Open(), $utf8)
            try { $writer.Write($payloadFiles[$key]) } finally { $writer.Dispose() }
        }
    } finally { $archive.Dispose() }
    $artifactBytes = [IO.File]::ReadAllBytes($zipPath)
    $trxXml = "<TestRun xmlns='http://microsoft.com/schemas/VisualStudio/TeamTest/2010'><Results><UnitTestResult testName='sample' outcome='Passed'/></Results><ResultSummary outcome='Completed'><Counters total='$TotalTests' executed='$TotalTests' passed='$TotalTests' failed='0' notExecuted='0'/></ResultSummary></TestRun>"
    [IO.File]::WriteAllText((Join-Path $trxDir 'results.trx'), $trxXml, $utf8)
    [IO.File]::WriteAllText((Join-Path $evidenceDir 'perf-smoke-report.txt'), "=== UNCAD_PERF_SMOKE ===`r`nVERDICT: PASS`r`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $evidenceDir 'migration-selftest-report.txt'), "=== UNCAD_MIGRATION_SELFTEST ===`r`n结论: PASS`r`n", $utf8)
    $trxEvidence = Get-ReleaseTrxEvidence -TrxDirectory $trxDir -RelativeDirectory "evidence/$base/trx"
    $reportRelBase = "evidence/$base"
    $manifest = New-ReleaseManifest `
        -GeneratedAtUtc ([DateTime]::UtcNow.AddSeconds(-90).ToString('o')) `
        -Version $Version -VersionLabel '3.9.0' -Channel 'stable' -Channels @('website', 'github-release') `
        -Source ([ordered]@{ commit = $Commit; branch = 'test'; dirty = $false; dirtyCount = 0; dirtyPaths = @(); tag = $Tag; tagCommit = $Commit }) `
        -Artifact ([ordered]@{ fileName = [IO.Path]::GetFileName($zipPath); sha256 = (Get-ReleaseSha256Hex -Path $zipPath); bytes = [int64]$artifactBytes.Length }) `
        -Bundle ([ordered]@{
            checksumsSha256 = (Get-ReleaseBytesSha256Hex ($utf8.GetBytes($payloadFiles['checksums.sha256'])))
            dllSha256 = (Get-ReleaseBytesSha256Hex ($utf8.GetBytes($payloadFiles['UNCAD.dll'])))
        }) `
        -Toolchain ([ordered]@{ dotnetSdk = 'test-sdk'; msbuildVersion = 'test-msbuild'; os = 'test-os'; powershell = $PSVersionTable.PSVersion.ToString(); configuration = 'Release'; buildMode = 'local'; autoCadReferences = 'local' }) `
        -Evidence ([ordered]@{
            verification = 'full'
            tests = [ordered]@{
                status = 'passed'; command = 'dotnet test'; total = [int]$trxEvidence.total
                executed = [int]$trxEvidence.executed; passed = [int]$trxEvidence.passed
                failed = [int]$trxEvidence.failed; skipped = [int]$trxEvidence.skipped
                trx = @($trxEvidence.trx)
            }
            gates = [ordered]@{
                perfSmoke = [ordered]@{
                    status = 'passed'; command = 'tests/run.ps1 -Command UNCAD_PERF_SMOKE'
                    report = (Get-ReleaseFileEvidence -Path (Join-Path $evidenceDir 'perf-smoke-report.txt') -RelativePath "$reportRelBase/perf-smoke-report.txt")
                }
                migrationSelftest = [ordered]@{
                    status = 'passed'; command = 'tests/run.ps1 -Command UNCAD_MIGRATION_SELFTEST'
                    report = (Get-ReleaseFileEvidence -Path (Join-Path $evidenceDir 'migration-selftest-report.txt') -RelativePath "$reportRelBase/migration-selftest-report.txt")
                }
                verifyPackage = [ordered]@{ status = 'passed'; bundle = 'passed'; staging = 'passed'; skipAutoCadCheck = $false }
            }
        }) `
        -Operator 'test-builder' -OperatorSource 'test'
    $manifestPath = Join-Path $Root ($base + '.manifest.json')
    Write-ReleaseManifestFile -Path $manifestPath -Manifest $manifest
    $progress = Join-Path $Root "$base.acceptance.log"
    $acceptance = Join-Path $Root "$base.acceptance.json"
    $cases = @(Get-ReleasePackageCases)
    $rows = @("ZIP SHA-256 $($manifest.artifact.sha256)", "UNCAD $Version DLL SHA-256 $($manifest.bundle.dllSha256)")
    $rows += @($cases | ForEach-Object { "PASS $_ 1.1s" })
    $rows += "Passed $($cases.Count)/$($cases.Count)"
    [IO.File]::WriteAllLines($progress, [string[]]$rows, $utf8)
    $receipt = [ordered]@{
        kind = 'uncad-package-acceptance'; schemaVersion = 1; version = $Version
        commit = $Commit; tag = $Tag; tagCommit = $Commit
        zipSha256 = $manifest.artifact.sha256; manifestSha256 = (Get-ReleaseSha256Hex $manifestPath)
        dllSha256 = $manifest.bundle.dllSha256; checksumsSha256 = $manifest.bundle.checksumsSha256
        progressSha256 = (Get-ReleaseSha256Hex $progress)
        startedAtUtc = $manifest.generatedAtUtc; completedAtUtc = [DateTime]::UtcNow.ToString('o')
    }
    Write-ReleaseManifestFile $acceptance $receipt
    return @{
        Acceptance = $acceptance; Receipt = $receipt; Progress = $progress
        Root = $Root; Version = $Version; ZipPath = $zipPath; ManifestPath = $manifestPath
        Manifest = $manifest; BaseName = $base; EvidenceDir = $evidenceDir; TrxDir = $trxDir
        ManifestSha256 = (Get-ReleaseSha256Hex -Path $manifestPath)
    }
}

function Invoke-Publish {
    param([string[]]$Arguments)
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& $script:HostExe -NoProfile -ExecutionPolicy Bypass -File $script:PublishScript @Arguments 2>&1 | Out-String)
        $exit = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previousEap
    }
    return @{ ExitCode = $exit; Output = $output }
}

function Invoke-PublishScenario {
    param(
        [Parameter(Mandatory = $true)][string]$StateRoot,
        [Parameter(Mandatory = $true)]$Fixture,
        [string]$Version,
        [string]$ExpectedCommit = '1111111111111111111111111111111111111111',
        [string]$Channel = 'website',
        [string[]]$AdditionalArgs = @(),
        [switch]$OmitApproval,
        [switch]$OmitManifestPath
    )
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = $Fixture.Version }
    $arguments = @('-Version', $Version, '-ZipPath', $Fixture.ZipPath)
    if (-not $OmitManifestPath) { $arguments += @('-ManifestPath', $Fixture.ManifestPath) }
    $arguments += @('-ExpectedCommit', $ExpectedCommit, '-Simulate', '-SimStateRoot', $StateRoot)
    if (-not $OmitApproval) { $arguments += @('-ApprovedBy', $approvedBy, '-ApprovalRef', $approvalRef) }
    if ($Channel -ne 'website') { $arguments += @('-Channel', $Channel) }
    if ($AdditionalArgs.Count -gt 0) { $arguments += $AdditionalArgs }
    return Invoke-Publish -Arguments $arguments
}

function Assert-PublishSucceeded($Result, [string]$Message) {
    if ($Result.ExitCode -ne 0) {
        throw "ASSERT FAILED: $Message (publish exited $($Result.ExitCode))`n--- output ---`n$($Result.Output)`n--------------"
    }
    Assert-Contains $Result.Output 'SHA-256=' $Message
}

function Assert-PublishRejected($Result, [string]$ExpectedCode, [string]$Message) {
    if ($Result.ExitCode -eq 0) {
        throw "ASSERT FAILED: $Message (expected rejection '$ExpectedCode', but publish exited 0)`n--- output ---`n$($Result.Output)`n--------------"
    }
    Assert-Contains $Result.Output $ExpectedCode $Message
}

function Read-SimState([string]$StateRoot) {
    $path = Join-Path $StateRoot 'releases.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    return (Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Get-SimRows([string]$StateRoot) {
    $state = Read-SimState $StateRoot
    if ($null -eq $state) { return @() }
    return @($state.items)
}

function Get-SimRow([string]$StateRoot, [string]$Version) {
    return @(Get-SimRows $StateRoot | Where-Object { [string]$_.version -eq $Version }) | Select-Object -First 1
}

function Get-SimLatestVersion([string]$StateRoot) {
    $latest = @(Get-SimRows $StateRoot | Where-Object { $_.isLatest -eq $true })
    if ($latest.Count -eq 0) { return $null }
    return [string]$latest[0].version
}

function Get-Ledger([string]$StateRoot) {
    $path = Join-Path $StateRoot 'publish-history.jsonl'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return @() }
    return @(Get-Content -LiteralPath $path -Encoding UTF8 |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        ForEach-Object { $_ | ConvertFrom-Json })
}

function Set-ManifestMutation {
    param(
        [Parameter(Mandatory = $true)]$Fixture,
        [Parameter(Mandatory = $true)][scriptblock]$Mutate
    )
    $manifest = Read-ReleaseManifest -Path $Fixture.ManifestPath
    & $Mutate $manifest
    Write-ReleaseManifestFile -Path $Fixture.ManifestPath -Manifest $manifest
}

$succeeded = $false
try {
    Write-Host ("Workspace: " + $script:Workspace)
    Write-Host ("PowerShell: " + $PSVersionTable.PSVersion.ToString() + "  host: " + $script:HostExe)
    Write-Host ''

    # Use an isolated config even if the developer has a global or local name.
    $configRoot = (New-CaseDirectory 'operator-name').FixtureRoot
    $previousConfig = $env:GIT_CONFIG
    try {
        $env:GIT_CONFIG = Join-Path $configRoot 'gitconfig'
        [IO.File]::WriteAllText($env:GIT_CONFIG, '')
        $name = Get-ReleaseGitUserName -Root $configRoot
        Assert-Equal 0 $LASTEXITCODE 'unset user.name leaves a successful Actions exit code'
        Assert-True ([string]::IsNullOrWhiteSpace($name)) 'missing name lets release.ps1 use its fallback'
        [IO.File]::WriteAllText($env:GIT_CONFIG, "[user]`nname = Test Operator`n")
        Assert-Equal 'Test Operator' (Get-ReleaseGitUserName -Root $configRoot) 'configured name is preserved'
    } finally {
        $env:GIT_CONFIG = $previousConfig
    }

    # ---------------------------------------------------------------- 1. normal publish + history
    Write-Host '[1] normal publish, history preserved, latest switches'
    $case = New-CaseDirectory 'normal-publish'
    $fix1 = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.1' -Payload 'first'
    $fix2 = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'second'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix1
    Assert-PublishSucceeded $result 'publish 3.9.0.1 succeeds'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'first publish becomes latest'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix2
    Assert-PublishSucceeded $result 'publish 3.9.0.2 succeeds'
    Assert-Equal '3.9.0.2' (Get-SimLatestVersion $case.StateRoot) 'second publish becomes latest'
    $oldRow = Get-SimRow $case.StateRoot '3.9.0.1'
    Assert-True ($null -ne $oldRow) 'old release row is preserved'
    Assert-Equal $false $oldRow.isLatest 'old release is demoted, not deleted'
    Assert-True (Test-Path -LiteralPath (Join-Path (Join-Path (Join-Path $case.StateRoot 'packages') '3.9.0.1') 'package.zip') -PathType Leaf) 'old release package bytes are still stored'
    $newRow = Get-SimRow $case.StateRoot '3.9.0.2'
    Assert-Equal $fix2.Manifest.artifact.sha256 $newRow.sha256 'stored artifact SHA-256 matches manifest'
    $storedPackage = Join-Path (Join-Path (Join-Path $case.StateRoot 'packages') '3.9.0.2') 'package.zip'
    Assert-Equal $fix2.Manifest.artifact.bytes ([int64](Get-Item -LiteralPath $storedPackage).Length) 'stored artifact byte size matches manifest'
    Assert-Equal $fix2.Manifest.artifact.sha256 (Get-ReleaseSha256Hex -Path $storedPackage) 'stored artifact bytes hash to the manifest SHA-256'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 2 $ledger.Count 'ledger has one record per publish'
    Assert-Equal 'published' $ledger[1].result 'ledger records published result'
    Assert-Equal $fix2.ManifestSha256 $ledger[1].manifest.sha256 'ledger binds manifest SHA-256'
    Assert-Equal $fix2.Manifest.artifact.sha256 $ledger[1].artifact.sha256 'ledger binds artifact SHA-256'
    Assert-Equal $commitOk $ledger[1].source.commit 'ledger binds source commit'
    Assert-Equal $approvedBy $ledger[1].approval.approvedBy 'ledger binds approver'
    Assert-Equal $approvalRef $ledger[1].approval.approvalRef 'ledger binds approval reference'

    # ---------------------------------------------------------------- 2. idempotent re-publish
    Write-Host ''
    Write-Host '[2] same-version identical-artifact re-publish is idempotent'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix2
    Assert-PublishSucceeded $result 'identical re-publish of 3.9.0.2 succeeds'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 3 $ledger.Count 'idempotent re-publish appends a record'
    Assert-Equal 'idempotent' $ledger[2].result 'ledger marks idempotent result'
    Assert-Equal $true $ledger[2].idempotent 'ledger marks idempotent=true'
    Assert-Equal '3.9.0.2' (Get-SimLatestVersion $case.StateRoot) 'idempotent re-publish keeps latest'

    # ---------------------------------------------------------------- 3. same-version different artifact
    Write-Host ''
    Write-Host '[3] same-version different artifact refused; explicit override archives history'
    $case = New-CaseDirectory 'same-version-overwrite'
    $fixA = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'A'
    $fixB = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'B') -Version '3.9.0.2' -Payload 'B'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fixA
    Assert-PublishSucceeded $result 'baseline 3.9.0.2 (artifact A) published'
    $shaA = $fixA.Manifest.artifact.sha256
    $shaB = $fixB.Manifest.artifact.sha256
    Assert-True ($shaA -ne $shaB) 'fixture A and B have different hashes'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fixB
    Assert-PublishRejected $result 'SAME_VERSION_CONFLICT' 'different artifact for same version is refused without override'
    $row = Get-SimRow $case.StateRoot '3.9.0.2'
    Assert-Equal $shaA $row.sha256 'refused overwrite leaves the existing artifact untouched'
    Assert-Equal '3.9.0.2' (Get-SimLatestVersion $case.StateRoot) 'refused overwrite leaves latest unchanged'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 'rejected' $ledger[$ledger.Count - 1].result 'refused overwrite is recorded as rejected'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fixB -AdditionalArgs @('-AllowReplaceExisting')
    Assert-PublishSucceeded $result 'explicit -AllowReplaceExisting publishes artifact B'
    $row = Get-SimRow $case.StateRoot '3.9.0.2'
    Assert-Equal $shaB $row.sha256 'override replaces the stored artifact with B'
    $ledger = Get-Ledger $case.StateRoot
    $replaceRecord = $ledger[$ledger.Count - 1]
    Assert-Equal 'replaced' $replaceRecord.result 'override is recorded as replaced'
    Assert-Equal $shaA $replaceRecord.replacedPrevious.sha256 'override record keeps previous artifact SHA-256'
    $archivePath = [string]$replaceRecord.replacedPrevious.archivedPath
    Assert-True (Test-Path -LiteralPath $archivePath -PathType Leaf) 'previous artifact bytes are archived before overwrite'
    Assert-Equal $shaA (Get-ReleaseSha256Hex -Path $archivePath) 'archived previous artifact hash matches'

    # ---------------------------------------------------------------- 4. SHA mismatch
    Write-Host ''
    Write-Host '[4] artifact SHA mismatch rejected (and latest unchanged)'
    $case = New-CaseDirectory 'sha-mismatch'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'tampered'
    [IO.File]::WriteAllBytes($fix.ZipPath, [Text.Encoding]::UTF8.GetBytes('tampered bytes after manifest was written'))
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'ARTIFACT_SHA_MISMATCH' 'tampered ZIP is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'SHA mismatch leaves latest unchanged'

    # ---------------------------------------------------------------- 5. version mismatch
    Write-Host ''
    Write-Host '[5] version mismatch rejected'
    $case = New-CaseDirectory 'version-mismatch'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'version'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -Version '3.9.0.3'
    Assert-PublishRejected $result 'VERSION_MISMATCH' '-Version that differs from manifest is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'version mismatch leaves latest unchanged'
    # A four-part protocol violation is rejected too.
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.version.full = '3.9.0' }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -Version '3.9.0'
    Assert-PublishRejected $result 'VERSION_MISMATCH' 'three-part version is rejected (D-032 four-part protocol)'

    # ---------------------------------------------------------------- 6. commit mismatch
    Write-Host ''
    Write-Host '[6] source commit mismatch rejected'
    $case = New-CaseDirectory 'commit-mismatch'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'commit'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -ExpectedCommit $commitOther
    Assert-PublishRejected $result 'COMMIT_MISMATCH' 'expected commit that differs from manifest is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'commit mismatch leaves latest unchanged'

    # ---------------------------------------------------------------- 7. missing evidence
    Write-Host ''
    Write-Host '[7] missing / incomplete evidence rejected'
    $case = New-CaseDirectory 'missing-evidence'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'perf-skipped') -Version '3.9.0.2' -Payload 'perf-skipped'
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.evidence.gates.perfSmoke.status = 'skipped' }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'EVIDENCE_MISSING' 'skipped PERF gate is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'skipped PERF leaves latest unchanged'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'tests-zero') -Version '3.9.0.2' -Payload 'tests-zero'
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.evidence.tests.total = 0; $m.evidence.tests.executed = 0; $m.evidence.tests.passed = 0; $m.evidence.tests.status = 'skipped' }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'EVIDENCE_MISSING' 'zero/skipped test evidence is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'missing test evidence leaves latest unchanged'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'trx-deleted') -Version '3.9.0.2' -Payload 'trx-deleted'
    Remove-Item -LiteralPath (Join-Path $fix.TrxDir 'results.trx') -Force
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'EVIDENCE_MISSING' 'missing TRX evidence file is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'missing TRX file leaves latest unchanged'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'package-only') -Version '3.9.0.2' -Payload 'package-only'
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.evidence.verification = 'package-only'; $m.toolchain.buildMode = 'package-only-ci'; $m.channels = @() }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'VERIFICATION_NOT_FULL' 'package-only build is rejected as not fully verified'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'package-only rejection leaves latest unchanged'

    # ---------------------------------------------------------------- 8. dirty source / approval / channel
    Write-Host ''
    Write-Host '[8] dirty source, missing approval, channel eligibility rejected'
    $case = New-CaseDirectory 'preconditions'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'dirty') -Version '3.9.0.2' -Payload 'dirty'
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.source.dirty = $true; $m.source.dirtyCount = 1; $m.source.dirtyPaths = @(' M src/Example.cs') }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'SOURCE_DIRTY' 'dirty source tree is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'dirty source leaves latest unchanged'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'no-approval') -Version '3.9.0.2' -Payload 'no-approval'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -OmitApproval
    Assert-PublishRejected $result 'APPROVAL_MISSING' 'publish without approval is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'missing approval leaves latest unchanged'

    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'channel') -Version '3.9.0.2' -Payload 'channel'
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.channels = @('website') }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -Channel 'github-release'
    Assert-PublishRejected $result 'CHANNEL_NOT_ALLOWED' 'channel not listed in manifest is rejected'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'channel rejection leaves latest unchanged'

    # Real (non-simulated) github-release promotion must fail before any network call.
    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'github-real') -Version '3.9.0.2' -Payload 'github-real'
    $realArgs = @('-Version', '3.9.0.2', '-ZipPath', $fix.ZipPath, '-ManifestPath', $fix.ManifestPath,
        '-ExpectedCommit', $commitOk, '-ApprovedBy', $approvedBy, '-ApprovalRef', $approvalRef,
        '-Channel', 'github-release')
    $result = Invoke-Publish -Arguments $realArgs
    Assert-PublishRejected $result 'CHANNEL_NOT_AUTOMATED' 'real github-release promotion is refused before login/upload'

    # ---------------------------------------------------------------- 9. -NoLatest
    Write-Host ''
    Write-Host '[9] -NoLatest uploads without switching latest'
    $case = New-CaseDirectory 'no-latest'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'no-latest'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -AdditionalArgs @('-NoLatest')
    Assert-PublishSucceeded $result '-NoLatest publish succeeds'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) '-NoLatest leaves latest unchanged'
    $row = Get-SimRow $case.StateRoot '3.9.0.2'
    Assert-True ($null -ne $row) '-NoLatest still uploads the version row'
    Assert-Equal $true $row.isEnabled '-NoLatest leaves the version enabled for download'
    Assert-Equal $false $row.isLatest '-NoLatest does not mark the version latest'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal $false $ledger[$ledger.Count - 1].latestChanged '-NoLatest ledger records latestChanged=false'

    # ---------------------------------------------------------------- 10. failures never switch latest
    Write-Host ''
    Write-Host '[10] simulated failures never switch latest (and latest-verify rolls back)'
    $case = New-CaseDirectory 'failures'
    $prior = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'prior') -Version '3.9.0.1' -Payload 'prior'
    $fix = New-ReleaseFixture -Root (Join-Path $case.FixtureRoot 'next') -Version '3.9.0.2' -Payload 'next'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $prior
    Assert-PublishSucceeded $result 'seed previous latest 3.9.0.1'

    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -AdditionalArgs @('-SimulateFailureAt', 'Upload')
    Assert-True ($result.ExitCode -ne 0) 'simulated upload failure exits non-zero'
    Assert-Contains $result.Output 'Simulated upload failure' 'upload failure is surfaced'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'upload failure leaves latest unchanged'
    Assert-True ($null -eq (Get-SimRow $case.StateRoot '3.9.0.2')) 'upload failure leaves no 3.9.0.2 row'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 'failed' $ledger[$ledger.Count - 1].result 'upload failure is recorded as failed'
    Assert-Equal 'upload' $ledger[$ledger.Count - 1].phase 'upload failure records the failing phase'

    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -AdditionalArgs @('-SimulateFailureAt', 'Download')
    Assert-True ($result.ExitCode -ne 0) 'simulated download-verify failure exits non-zero'
    Assert-Contains $result.Output 'Simulated download verification failure' 'download failure is surfaced'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'download-verify failure leaves latest unchanged'
    $row = Get-SimRow $case.StateRoot '3.9.0.2'
    Assert-True ($null -ne $row) 'download-verify failure happens after upload'
    Assert-Equal $false $row.isLatest 'download-verify failure leaves uploaded row non-latest'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 'failed' $ledger[$ledger.Count - 1].result 'download-verify failure is recorded as failed'
    Assert-Equal 'download-verify' $ledger[$ledger.Count - 1].phase 'download-verify failure records the failing phase'

    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -AdditionalArgs @('-SimulateFailureAt', 'Latest')
    Assert-True ($result.ExitCode -ne 0) 'simulated latest-switch failure exits non-zero'
    Assert-Contains $result.Output 'Simulated latest-switch failure' 'latest-switch failure is surfaced'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'latest-switch failure leaves latest unchanged'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 'latest-switch' $ledger[$ledger.Count - 1].phase 'latest-switch failure records the failing phase'

    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -AdditionalArgs @('-SimulateFailureAt', 'LatestVerify')
    Assert-True ($result.ExitCode -ne 0) 'latest-verify failure exits non-zero'
    Assert-Contains $result.Output 'LATEST_VERIFY_FAILED' 'latest-verify failure is reported'
    Assert-Contains $result.Output 'ROLLBACK_OK' 'rollback completion is reported after latest-verify failure'
    Assert-Equal '3.9.0.1' (Get-SimLatestVersion $case.StateRoot) 'latest-verify failure rolls latest back to the previous version'
    $rolledBackRow = Get-SimRow $case.StateRoot '3.9.0.2'
    Assert-Equal $false $rolledBackRow.isLatest 'rolled-back version is no longer latest'
    $ledger = Get-Ledger $case.StateRoot
    Assert-Equal 'failed' $ledger[$ledger.Count - 1].result 'latest-verify failure is recorded as failed'
    Assert-Equal 'latest-verify' $ledger[$ledger.Count - 1].phase 'latest-verify failure records the failing phase'
    Assert-Equal '3.9.0.1' $ledger[$ledger.Count - 1].latestAfter 'latest-verify ledger records the restored latest'

    # ---------------------------------------------------------------- 11. same artifact to both channels
    Write-Host ''
    Write-Host '[11] same verified artifact promoted to website and github-release'
    $case = New-CaseDirectory 'both-channels'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'both'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishSucceeded $result 'same artifact published to website channel'
    $websiteLedger = (Get-Ledger $case.StateRoot)[-1]
    Assert-Equal 'website' $websiteLedger.channel 'website ledger record has channel=website'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -Channel 'github-release'
    Assert-PublishSucceeded $result 'same artifact promoted to github-release channel (simulation)'
    $ledger = Get-Ledger $case.StateRoot
    $githubLedger = $ledger[$ledger.Count - 1]
    Assert-Equal 'github-release' $githubLedger.channel 'github-release ledger record has the right channel'
    Assert-Equal $websiteLedger.artifact.sha256 $githubLedger.artifact.sha256 'both channels used the identical ZIP SHA-256'
    Assert-Equal $websiteLedger.manifest.sha256 $githubLedger.manifest.sha256 'both channels used the identical manifest SHA-256'
    Assert-Equal $websiteLedger.source.commit $githubLedger.source.commit 'both channels bind the same source commit'
    $state = Read-SimState $case.StateRoot
    $releaseNode = $state.github.releases.'v3.9.0'
    $asset = $releaseNode.assets.('UNCAD-Pro-v3.9.0.2.zip')
    Assert-Equal $fix.Manifest.artifact.sha256 ([string]$asset.sha256) 'github-release asset records the same artifact SHA-256'
    Assert-Equal $fix.Manifest.artifact.sha256 (Get-ReleaseSha256Hex -Path ([string]$asset.storePath)) 'github-release stored asset bytes match the verified artifact'
    Assert-True (Test-Path -LiteralPath ([string]$releaseNode.assets.('UNCAD-Pro-v3.9.0.2.manifest.json').storePath) -PathType Leaf) 'manifest is attached to the github-release asset set'
    Assert-Equal '3.9.0.2' (Get-SimLatestVersion $case.StateRoot) 'github-release promotion does not change the website latest'

    # ---------------------------------------------------------------- 12. manifest default path
    Write-Host ''
    Write-Host '[12] manifest resolves automatically from the ZIP name'
    $case = New-CaseDirectory 'default-manifest-path'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot -Version '3.9.0.2' -Payload 'default-manifest'
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix -OmitManifestPath
    Assert-PublishSucceeded $result 'publish finds <zip>.manifest.json without -ManifestPath'

    Write-Host '[13] source, package and runtime evidence binding'
    $case = New-CaseDirectory 'acceptance'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot
    foreach ($key in @('tag','tagCommit','commit','manifestSha256','zipSha256','checksumsSha256','dllSha256','progressSha256','startedAtUtc','completedAtUtc')) {
        $saved = $fix.Receipt[$key]
        $fix.Receipt[$key] = switch ($key) {
            startedAtUtc { '2001-01-01T00:00:00Z' }
            completedAtUtc { '2099-01-01T00:00:00Z' }
            default { '0' * $saved.Length }
        }
        Write-ReleaseManifestFile $fix.Acceptance $fix.Receipt
        $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
        Assert-PublishRejected $result 'ACCEPTANCE_INVALID' "stale or mismatched $key blocked"
        $fix.Receipt[$key] = $saved
    }
    Remove-Item -LiteralPath $fix.Acceptance -Force
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'ACCEPTANCE_INVALID' 'missing acceptance blocked'
    $rows = [IO.File]::ReadAllText($fix.Progress).Replace('PASS UNCAD_PACKAGE_SELFTEST','FAIL UNCAD_PACKAGE_SELFTEST')
    [IO.File]::WriteAllText($fix.Progress, $rows)
    $fix.Receipt.progressSha256 = Get-ReleaseSha256Hex $fix.Progress
    Write-ReleaseManifestFile $fix.Acceptance $fix.Receipt
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    Assert-PublishRejected $result 'ACCEPTANCE_INVALID' 'failed package case despite matching log digest blocked'
    $fix = New-ReleaseFixture -Root $case.FixtureRoot
    Set-ManifestMutation -Fixture $fix -Mutate { param($m) $m.source.tag = 'v0.0.1'; $m.bundle.checksumsSha256 = '0' * 64; $m.evidence.tests.trx = @($null) }
    $result = Invoke-PublishScenario -StateRoot $case.StateRoot -Fixture $fix
    foreach ($code in @('TAG_MISMATCH','BUNDLE_MISMATCH','EVIDENCE_MISSING')) {
        Assert-PublishRejected $result $code "independent check $code rejected"
    }
    Assert-True ($null -eq (Get-SimLatestVersion $case.StateRoot)) 'failed acceptance never promoted'
    $workflow = [IO.File]::ReadAllText((Join-Path $root '.github/workflows/release.yml'))
    Assert-Contains $workflow 'contents: read' 'candidate workflow is read-only'
    Assert-Contains $workflow 'release.ps1 -PackageOnly -NoRestore' 'candidate workflow uses package-only'
    Assert-True ($workflow -notmatch 'contents:\s*write|gh\s+release|--clobber|GH_TOKEN|action-gh-release|publish-release\.ps1') 'candidate workflow has no release publisher'
    # Call the gate directly, rebinding the manifest and log after each synthetic change.
    # Otherwise an unrelated stale digest would hide the reason for rejection.
    Write-Host '[14] evidence identity, pass consistency and serialized case times'
    $controls = @('valid','dot-single','distinct','warning','perf-detail','rounding')
    $cases = $controls + @('dot-alias','copy','case-alias','parent','run-error','error-count',
        'two-summaries','two-counters','result-count','perf-mixed','perf-disagree','migration-mixed',
        'short-window','zero-window','too-short-after-rounding')
    if ([IO.Path]::DirectorySeparatorChar -eq '/') { $cases += @('symlink','linked-parent','linked-report') }
    foreach ($mode in $cases) {
        $fix = New-ReleaseFixture -Root (New-CaseDirectory "evidence-$mode").FixtureRoot
        $m = $fix.Manifest
        $tests = $m.evidence.tests
        $trx = $tests.trx[0]
        $file = Join-Path $fix.Root $trx.relativePath
        $xml = [IO.File]::ReadAllText($file)
        if ($mode -in @('dot-alias','copy','case-alias','distinct')) {
            $second = @{} + $trx
            $second.relativePath = $trx.relativePath.Replace('/trx/','/trx/./')
            if ($mode -ne 'dot-alias') {
                $name = if ($mode -eq 'case-alias') { 'RESULTS.trx' } else { 'second.trx' }
                $path = Join-Path $fix.TrxDir $name
                if (!(Test-Path -LiteralPath $path)) {
                    $content = if ($mode -eq 'copy') { $xml } else { $xml.Replace('sample','second') }
                    [IO.File]::WriteAllText($path, $content)
                }
                $second = Get-ReleaseFileEvidence $path ($trx.relativePath.Replace('results.trx',$name))
                $second.fileName = $name
            }
            $tests.trx = @($trx, $second)
            $tests.passed = $tests.executed = $tests.total = 2
        }
        switch ($mode) {
            'dot-single' { $trx.relativePath = $trx.relativePath.Replace('/trx/','/trx/./') }
            'parent' { $trx.relativePath = $trx.relativePath.Replace('/trx/','/trx/../trx/') }
            'linked-parent' {
                New-Item -ItemType SymbolicLink -Path (Join-Path $fix.Root 'link') -Target $fix.TrxDir | Out-Null
                $trx.relativePath = 'link/results.trx'
            }
            'symlink' {
                [IO.File]::Move($file, "$file.original")
                New-Item -ItemType SymbolicLink -Path $file -Target "$file.original" | Out-Null
            }
            'linked-report' {
                $path = Join-Path $fix.Root $m.evidence.gates.perfSmoke.report.relativePath
                [IO.File]::Move($path, "$path.original")
                New-Item -ItemType SymbolicLink -Path $path -Target "$path.original" | Out-Null
            }
            'warning' { $xml = $xml.Replace('</ResultSummary>',"<RunInfos><RunInfo outcome='Warning'/></RunInfos></ResultSummary>") }
            'run-error' { $xml = $xml.Replace('</ResultSummary>',"<RunInfos><RunInfo outcome='Error'/></RunInfos></ResultSummary>") }
            'error-count' { $xml = $xml.Replace('<Counters ',"<Counters error='1' ") }
            'two-summaries' { $xml = $xml.Replace('</TestRun>',"<ResultSummary outcome='Failed'/></TestRun>") }
            'two-counters' { $xml = $xml.Replace('</ResultSummary>',"<Counters failed='1'/></ResultSummary>") }
            'result-count' { $xml = $xml.Replace('</Results>',"<UnitTestResult outcome='Passed'/></Results>") }
            'short-window' { $fix.Receipt.completedAtUtc = (Get-ReleaseUtc $fix.Receipt.startedAtUtc).AddSeconds(1).ToString('o') }
            'zero-window' { $fix.Receipt.completedAtUtc = $fix.Receipt.startedAtUtc }
            { $_ -in @('rounding','too-short-after-rounding') } {
                $duration = if ($mode -eq 'rounding') { 40515 } else { 40514 }
                $fix.Receipt.completedAtUtc = (Get-ReleaseUtc $fix.Receipt.startedAtUtc).AddMilliseconds($duration).ToString('o')
                [IO.File]::WriteAllText($fix.Progress, [IO.File]::ReadAllText($fix.Progress).Replace('1.1s','1,1s'))
                $fix.Receipt.progressSha256 = Get-ReleaseSha256Hex $fix.Progress
            }
        }
        if ($mode -in @('run-error','warning','error-count','two-summaries','two-counters','result-count')) {
            [IO.File]::WriteAllText($file, $xml)
            $tests.trx = @(Get-ReleaseFileEvidence $file $trx.relativePath)
        }
        if ($mode -like 'perf-*' -or $mode -eq 'migration-mixed') {
            $gate = $m.evidence.gates.perfSmoke
            $report = "=== UNCAD_PERF_SMOKE ===`nVERDICT: FAIL`nVERDICT: PASS"
            if ($mode -eq 'perf-detail') { $report = "=== UNCAD_PERF_SMOKE ===`n  结论: PASS（余量 1 ms）`nVERDICT: PASS" }
            if ($mode -eq 'perf-disagree') { $report = "=== UNCAD_PERF_SMOKE ===`n  结论: FAIL（超预算 1 ms）`nVERDICT: PASS" }
            if ($mode -eq 'migration-mixed') {
                $gate = $m.evidence.gates.migrationSelftest
                $report = "=== UNCAD_MIGRATION_SELFTEST ===`n结论: FAIL`n结论: PASS"
            }
            $path = Join-Path $fix.Root $gate.report.relativePath
            [IO.File]::WriteAllText($path, $report)
            $gate.report = Get-ReleaseFileEvidence $path $gate.report.relativePath
        }
        Write-ReleaseManifestFile $fix.ManifestPath $m
        $fix.Receipt.manifestSha256 = Get-ReleaseSha256Hex $fix.ManifestPath
        Write-ReleaseManifestFile $fix.Acceptance $fix.Receipt
        $problems = @(Get-ReleasePromotionProblems -Manifest (Read-ReleaseManifest $fix.ManifestPath) `
            -Version $fix.Version -ExpectedCommit $commitOk -Channel 'website' -ZipPath $fix.ZipPath `
            -ArtifactSha256 $m.artifact.sha256 -ArtifactBytes $m.artifact.bytes -EvidenceRoot $fix.Root `
            -ManifestSha256 $fix.Receipt.manifestSha256 -ZipBytes ([IO.File]::ReadAllBytes($fix.ZipPath)))
        $expected = if ($mode -in $controls) { '^$' } elseif ($mode -match 'window|too-short') { '^ACCEPTANCE_INVALID:' } else { '^EVIDENCE_' }
        Assert-True (($problems -join ' / ') -match $expected) "$mode expects $expected, got [$($problems -join ' / ')]"
    }
    # Run identity survives re-encoding. Test names are not execution IDs.
    $runId = [guid]::NewGuid()
    $execution = [guid]::NewGuid()
    $sample = "<UnitTestResult testName='sample' executionId='$execution' outcome='Passed'/>"
    $one = "<TestRun id='$runId'><Results>$sample</Results><ResultSummary outcome='Completed'><Counters total='1' executed='1' passed='1' failed='0' notExecuted='0'/></ResultSummary></TestRun>"
    foreach ($mode in @('bom-copy','same-run','new-run','same-execution','new-execution')) {
        $seenRuns = @{}
        $rows = $one
        if ($mode -like '*-execution') {
            $extra = if ($mode -eq 'new-execution') { $sample.Replace("$execution", "$([guid]::NewGuid())") } else { $sample }
            $rows = $one.Replace($sample, $sample + $extra).Replace("='1'", "='2'")
        } else {
            $null = Get-VerifiedReleaseTrxCounters ([Text.Encoding]::UTF8.GetBytes($one)) $seenRuns
            if ($mode -ne 'bom-copy') { $rows = $one.Replace("$execution", "$([guid]::NewGuid())") }
            if ($mode -eq 'new-run') { $rows = $rows.Replace("$runId", "$([guid]::NewGuid())") }
        }
        $bytes = [Text.Encoding]::UTF8.GetBytes($rows)
        if ($mode -eq 'bom-copy') { $bytes = [byte[]](@(239,187,191) + $bytes) }
        $accepted = $true
        try { $null = Get-VerifiedReleaseTrxCounters $bytes $seenRuns }
        catch { $accepted = $false }
        Assert-True ($accepted -eq ($mode -like 'new-*')) "TRX identity: $mode"
    }
    $succeeded = $true
    Write-Host ''
    Write-Host ("Release provenance regression checks passed ({0} checks)." -f $script:CheckCount)
} finally {
    foreach ($name in $previousEnv.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previousEnv[$name], 'Process')
    }
    if ($succeeded) {
        Remove-Item -LiteralPath $script:Workspace -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Write-Host ("FAILED: workspace kept for inspection: " + $script:Workspace)
    }
}
