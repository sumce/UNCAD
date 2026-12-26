# Test a trusted release ZIP in AutoCAD 2022. Run from the same source tag.
# Never installs the plugin. Evidence stays under the ignored tmp directory.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Zip,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [string]$AutoCADDir = 'D:\Program Files\Autodesk\AutoCAD 2022',
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$zipFile = (Resolve-Path -LiteralPath $Zip).ProviderPath
$sha = (Get-FileHash -LiteralPath $zipFile -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $sha -ne $ExpectedSha256) { throw 'Package ZIP SHA-256 mismatch.' }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
$root = Join-Path $repo ('tmp\package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$log = Join-Path $root 'progress.log'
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
$cases = @(
    'UNCAD_PACKAGE_SELFTEST', 'UNCAD_BATCHPLOT_SAFETY_SELFTEST', 'UNCAD_LINEENTRY_SELFTEST', 'UNCAD_TRACE_SELFTEST',
    'UNCAD_TRACE_BATCH_SELFTEST', 'UNCAD_XWORK_SELFTEST', 'UNCAD_XSEARCH_SELFTEST',
    'UNCAD_PERF_SMOKE', 'UNCAD_MIGRATION_SELFTEST', 'UNCAD_U1PDF_SELFTEST', 'UNCAD_U1DWG_SELFTEST',
    'UNCAD_TABLE_FILL_SELFTEST', 'UNCAD_U1Q_SELFTEST', 'UNCAD_XLAYOUT_SELFTEST',
    'UNCAD_XLAYOUT_GEOMETRY_SELFTEST', 'UNCAD_RESERVE_LOCATE_SELFTEST', 'UNCAD_XAUTO_RELINK_SELFTEST',
    'UNCAD_LABEL_ALIGN_SELFTEST', 'UNCAD_HOSE_SELFTEST', 'UNCAD_XFRAME_SELFTEST',
    'UNCAD_UNR_SELFTEST', 'UNCAD_XMERGE_SELFTEST', 'UNCAD_BENT_POLYLINE_SELFTEST',
    'UNCAD_DEAD_ASSOCIATION_SELFTEST', 'UNCAD_CURVE_ROUTE_SELFTEST', 'UNCAD_ROUTE_PREVIEW_SELFTEST',
    'UNCAD_LEGACY_TRAY_SELFTEST', 'UNCAD_RUANGUAN_GW_SELFTEST', 'UNCAD_SCOPED_SCAN_SELFTEST',
    'UNCAD_DIMSTAT_SELFTEST', 'UNCAD_ROUTE_INSPECT_SELFTEST', 'UNCAD_MARKER_SELFTEST',
    'UNCAD_U1DT_SELFTEST', 'UNCAD_COLOR_SELFTEST', 'UNCAD_DOWNSTREAM_SELFTEST',
    'UNCAD_PERFORMANCE_SELFTEST', 'UNCAD_BENCHMARK_SELFTEST', 'UNCAD_XLAYOUT_BENCHMARK'
)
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
