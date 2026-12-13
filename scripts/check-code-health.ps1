#Requires -Version 7.0
# Report-only for findings; a failed build or report execution is not a clean audit.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'tmp/code-health'
$report = Join-Path $outDir 'report.txt'
$log = Join-Path $outDir 'build.log'
$rules = 'IDE0005|IDE0051|IDE0052|IDE0059|IDE0060|CS0162|CS0169|CS0414'

New-Item -ItemType Directory -Path $outDir -Force | Out-Null
Set-Content -LiteralPath $report -Encoding utf8 -Value 'UNCAD code health report (advisory)'
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }

function Add-Report([string]$line) {
    Add-Content -LiteralPath $report -Encoding utf8 -Value $line
    Write-Host $line
}

Push-Location $root
try {
    $head = & git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve HEAD.' }
    Add-Report "Commit: $head"
    Add-Report 'Resource identity: committed HEAD blobs, not uncommitted working-tree contents.'
    Add-Report 'Diagnostic build: working tree; CI uses a clean checkout.'
    Add-Report ''

    # Exact Git blob identity, not filename similarity. Deliberate packaging copies
    # and license notices may be required; never automatically remove them.
    $entries = & git -c core.quotepath=false ls-tree -r HEAD -- src/UNCAD/Assets src/UNCAD/Resources src/UNCAD/Web bundle/UNCAD.bundle vendor/la-batchplot/resources vendor/la-batchplot/LICENSE
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate committed resources.' }
    $resources = @(foreach ($entry in $entries) {
        if ($entry -match '^100[0-7]{3} blob ([0-9a-f]+)\t(.+)$') {
            [pscustomobject]@{ Sha = $Matches[1]; Path = $Matches[2] }
        }
    })
    $duplicates = @($resources | Group-Object Sha | Where-Object Count -gt 1 | Sort-Object Name)
    Add-Report ("Exact duplicate resource groups: {0} (of {1} tracked files)" -f $duplicates.Count, $resources.Count)
    foreach ($group in $duplicates) {
        Add-Report ("  Blob {0}" -f $group.Name)
        foreach ($item in ($group.Group | Sort-Object Path)) {
            Add-Report ("    {0}" -f $item.Path)
        }
    }
    Add-Report ''
    Add-Report 'Running opt-in Roslyn/compiler diagnostics on UNCAD.csproj (compile only).'

    & dotnet build src/UNCAD/UNCAD.csproj -c Release --no-incremental --nologo -v:minimal -p:UseAutoCadNuGet=true -p:CodeHealthAudit=true -p:TreatWarningsAsErrors=false 2>&1 |
        Tee-Object -FilePath $log | Out-Host
    $buildExit = $LASTEXITCODE

    $findings = @(Select-String -LiteralPath $log -Pattern "\bwarning ($rules)\b" |
        ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique)
    Add-Report ''
    Add-Report ("Selected diagnostic lines (deduplicated): {0}" -f $findings.Count)
    foreach ($finding in $findings) { Add-Report $finding }
    Add-Report "Build exit code: $buildExit"
    Add-Report 'A finding is a review candidate, not proof of dead code. Zero findings is not proof of reachability.'
    Add-Report 'Review XAML, AutoCAD command registration, reflection, serialization, tests, JS and old DWG compatibility before deletion.'
    if ($buildExit -ne 0) { throw 'Audit compilation failed; diagnostic coverage is incomplete.' }
}
catch {
    Add-Report ("AUDIT INCOMPLETE: {0}" -f $_.Exception.Message)
    throw
}
finally {
    Pop-Location
}
