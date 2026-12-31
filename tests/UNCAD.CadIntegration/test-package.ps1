# Test a trusted release ZIP in AutoCAD 2022. Run from the same source tag.
# Never installs the plugin. With -ManifestPath, produce promotion evidence
# next to the exact ZIP after all package cases pass. Local logs stay in tmp.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Zip,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [string]$AutoCADDir = 'D:\Program Files\Autodesk\AutoCAD 2022',
    [switch]$NoRestore,
    [string]$ManifestPath
)
$ErrorActionPreference = 'Stop'
$zipFile = (Resolve-Path -LiteralPath $Zip).ProviderPath
$sha = (Get-FileHash -LiteralPath $zipFile -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $sha -ne $ExpectedSha256) { throw 'Package ZIP SHA-256 mismatch.' }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
. (Join-Path $repo 'scripts\release-provenance.ps1')
if ($ManifestPath) {
    if (!$ExpectedSha256) { throw 'Acceptance requires the independently recorded -ExpectedSha256.' }
    $manifestSha = Get-ReleaseSha256Hex $ManifestPath
    $manifest = Read-ReleaseManifest $ManifestPath
    Assert-ReleaseCheckout $repo $manifest
    if ($manifest.artifact.sha256 -ne $sha -or $manifest.artifact.fileName -ne [IO.Path]::GetFileName($zipFile) -or
        $manifest.channel -ne 'stable' -or $manifest.evidence.verification -ne 'full' -or !$manifest.channels) {
        throw 'Not a matching full-gate release candidate.'
    }
    Assert-ReleaseZip ([IO.File]::ReadAllBytes($zipFile)) $manifest
}
$started = [DateTime]::UtcNow.ToString('o')
$root = Join-Path $repo ('tmp\package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$log = Join-Path $root 'progress.log'
if ($ManifestPath) {
    $receipt = [IO.Path]::ChangeExtension($zipFile, '.acceptance.json')
    if (Test-Path -LiteralPath $receipt) {
        # Failed reruns must not leave a usable previous receipt.
        Move-Item -LiteralPath $receipt -Destination (Join-Path $root 'previous.acceptance.json')
    }
}
$package = Join-Path $root 'extracted'
$bundle = Join-Path $package 'bundle\UNCAD.bundle'
"Test output $root" | Tee-Object -FilePath $log
"ZIP SHA-256 $sha" | Tee-Object -FilePath $log -Append
Expand-Archive -LiteralPath $zipFile -DestinationPath $package
& (Join-Path $package 'installer.ps1') -Mode VerifyPackage -SkipAutoCadCheck *> (Join-Path $root 'verify.log')
if ($LASTEXITCODE -ne 0) { throw "VerifyPackage failed. See $root\verify.log" }
$module = Join-Path $bundle 'UNCAD.dll'
$version = [Reflection.AssemblyName]::GetAssemblyName($module).Version
"UNCAD $version DLL SHA-256 $((Get-FileHash -LiteralPath $module -Algorithm SHA256).Hash)" | Tee-Object -FilePath $log -Append
$buildArgs = @('build', (Join-Path $PSScriptRoot 'UNCAD.CadIntegration.csproj'), '-c', 'Release', '--nologo')
if ($NoRestore) { $buildArgs += '--no-restore' }
& dotnet @buildArgs *> (Join-Path $root 'fixture.log')
if ($LASTEXITCODE -ne 0) { throw "Fixture build failed. See $root\fixture.log" }

$reports = @{
    UNCAD_TRACE_PERF_REPORT = 'trace.txt'
    UNCAD_XWORK_PERF_REPORT = 'xwork.txt'
    UNCAD_CAD_PERFORMANCE_REPORT = 'commands.txt'
    UNCAD_SCOPED_SCAN_REPORT = 'scan.txt'
    UNCAD_MIGRATION_SELFTEST_REPORT = 'migration.txt'
    UNCAD_DOWNSTREAM_REPORT = 'downstream.txt'
    UNCAD_PERF_SMOKE_REPORT = 'perf.txt'
    UNCAD_XLAYOUT_SELFTEST_REPORT = 'layout.txt'
    UNCAD_XFRAME_SELFTEST_REPORT = 'xframe.txt'
    UNCAD_BENCHMARK_REPORT = 'benchmark.json'
    UNCAD_XLAYOUT_BENCHMARK_REPORT = 'layout-benchmark.json'
}
foreach ($key in @($reports.Keys)) { $reports[$key] = Join-Path $root $reports[$key] }
$cases = @(Get-ReleasePackageCases)
$failed = @()
foreach ($case in $cases) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $caseLog = Join-Path $root "$case.log"
    try {
        & (Join-Path $PSScriptRoot 'run.ps1') -Command $case -AutoCADDir $AutoCADDir -PackageBundle $bundle -ReportPaths $reports *> $caseLog
        $state = 'PASS'
    } catch {
        $failed += $case
        $state = 'FAIL'
        $_ | Out-String | Add-Content -LiteralPath $caseLog
    }
    "$state $case $([Math]::Round($timer.Elapsed.TotalSeconds, 2))s" | Tee-Object -FilePath $log -Append
    if ($case -eq 'UNCAD_PACKAGE_SELFTEST' -and $failed.Count) {
        throw "Could not prove AutoCAD loaded the requested package. See $caseLog"
    }
}
"Passed $($cases.Count - $failed.Count)/$($cases.Count)" | Tee-Object -FilePath $log -Append
if ($failed.Count) { throw "Failed tests $($failed -join ', '). See $root" }
foreach ($file in $reports.Values) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or !(Get-Item -LiteralPath $file).Length) {
        throw "Missing report $file"
    }
}

if ($ManifestPath) {
    Assert-ReleaseCheckout $repo $manifest
    if ((Get-ReleaseSha256Hex $zipFile) -ne $sha -or (Get-ReleaseSha256Hex $ManifestPath) -ne $manifestSha -or
        (Get-ReleaseSha256Hex $module) -ne $manifest.bundle.dllSha256 -or
        (Get-ReleaseSha256Hex (Join-Path $bundle 'checksums.sha256')) -ne $manifest.bundle.checksumsSha256 -or
        $version.ToString() -ne $manifest.version.full) { throw 'Package or manifest changed during acceptance.' }
    $progress = [IO.Path]::ChangeExtension($zipFile, '.acceptance.log')
    # Omit the temporary directory from the portable record.
    [IO.File]::WriteAllLines($progress, [string[]](Get-Content -LiteralPath $log | Select-Object -Skip 1),
        (New-Object Text.UTF8Encoding($false)))
    $result = [ordered]@{
        kind = 'uncad-package-acceptance'; schemaVersion = 1; version = $version.ToString()
        commit = $manifest.source.commit; tag = $manifest.source.tag; tagCommit = $manifest.source.tagCommit
        zipSha256 = $sha; manifestSha256 = $manifestSha; dllSha256 = $manifest.bundle.dllSha256
        checksumsSha256 = $manifest.bundle.checksumsSha256; progressSha256 = (Get-ReleaseSha256Hex $progress)
        startedAtUtc = $started; completedAtUtc = [DateTime]::UtcNow.ToString('o')
    }
    Write-ReleaseManifestFile $receipt $result
    Get-VerifiedPackageAcceptance $zipFile $manifest $manifestSha
}
