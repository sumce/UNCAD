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
$diagnosticPattern = '^(?<path>.+?)\((?<line>\d+),(?<col>\d+)\): warning (?<rule>[A-Za-z]+\d+): (?<msg>.+?) \(https?://[^)]*\) \[(?<project>.+?)\]$'

New-Item -ItemType Directory -Path $outDir -Force | Out-Null
Set-Content -LiteralPath $report -Encoding utf8 -Value 'UNCAD code health report (advisory)'
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }

function Add-Report([string]$line) {
    Add-Content -LiteralPath $report -Encoding utf8 -Value $line
    Write-Host $line
}

# Diagnostic paths and git output are repository-relative so the report is
# comparable between a local checkout and a hosted runner.
function Get-RepoRelativePath([string]$path) {
    $normalized = $path.Replace('\', '/')
    $prefix = $root.Replace('\', '/').TrimEnd('/') + '/'
    if ($normalized.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        return $normalized.Substring($prefix.Length)
    }
    return $normalized
}

# The diagnostic column points at the declared identifier for IDE0051/IDE0052.
# Reading it from the source avoids parsing localized warning text.
function Get-CandidateIdentifier([string]$path, [int]$line, [int]$column) {
    $full = Join-Path $root $path
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { return '' }
    $lines = [IO.File]::ReadAllLines($full)
    if ($line -lt 1 -or $line -gt $lines.Count) { return '' }
    $text = $lines[$line - 1]
    $index = [Math]::Max(0, $column - 1)
    if ($index -ge $text.Length) { return '' }
    $match = [regex]::Match($text.Substring($index), '^[A-Za-z_][A-Za-z0-9_]*')
    return $match.Value
}

function Get-TextReferences([string]$identifier, [string]$declarationPath) {
    if ([string]::IsNullOrEmpty($identifier)) { return @() }
    $hits = @(& git -c core.quotepath=false grep -n -I -F -e $identifier -- . 2>$null)
    return @($hits | Where-Object {
        -not $_.StartsWith($declarationPath + ':', [StringComparison]::OrdinalIgnoreCase)
    })
}

function Count-GrepLines([string]$pattern, [string[]]$paths) {
    $hits = @(& git -c core.quotepath=false grep -n -I -E -e $pattern -- @paths 2>$null)
    return $hits.Count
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

    # WPF compiles the project more than once and the log repeats each warning
    # for the project and its temporary WPF project. Write-time duplicate output
    # must not inflate the review list.
    $rawFindings = @(foreach ($line in (Get-Content -LiteralPath $log -Encoding utf8)) {
        if ($line -notmatch "\bwarning ($rules)\b") { continue }
        if ($line -match $diagnosticPattern) {
            [pscustomobject]@{
                Path = Get-RepoRelativePath $Matches.path
                Line = [int]$Matches.line
                Column = [int]$Matches.col
                Rule = $Matches.rule
                Message = $Matches.msg.Trim()
            }
        }
        else {
            [pscustomobject]@{ Path = ''; Line = 0; Column = 0; Rule = ''; Message = $line.Trim() }
        }
    })
    $findings = @($rawFindings | Group-Object Path, Line, Rule, Message |
        ForEach-Object { $_.Group[0] } | Sort-Object Path, Line, Rule)
    Add-Report ''
    Add-Report ("Selected diagnostics (unique): {0} (raw warning lines matched: {1}; repeated WPF/compiler passes collapsed)" -f $findings.Count, $rawFindings.Count)
    foreach ($group in ($findings | Where-Object Rule | Group-Object Rule | Sort-Object Name)) {
        Add-Report ("  {0}: {1}" -f $group.Name, $group.Count)
    }
    Add-Report ''
    Add-Report 'Diagnostic lines (unique, path:line: rule: message):'
    foreach ($finding in $findings) {
        if ($finding.Path) {
            Add-Report ("  {0}:{1}: {2}: {3}" -f $finding.Path, $finding.Line, $finding.Rule, $finding.Message)
        }
        else {
            Add-Report ("  " + $finding.Message)
        }
    }

    # IDE0051/IDE0052 prove a private member is unused by the compiler, but not
    # that dynamic code (XAML, reflection, serialization, scripts, JS, tests) can
    # never reach it. Search for the identifier outside the declaration file and
    # report what a reviewer must check before deleting it.
    $candidates = @($findings | Where-Object {
        $_.Path -and $_.Rule -in @('IDE0051', 'IDE0052', 'CS0169', 'CS0414')
    })
    Add-Report ''
    Add-Report ("Unused-member candidates to cross-check (review aid, not deletion proof): {0}" -f $candidates.Count)
    foreach ($candidate in $candidates) {
        $identifier = Get-CandidateIdentifier $candidate.Path $candidate.Line $candidate.Column
        if (-not $identifier) {
            Add-Report ("  {0}:{1} [{2}] identifier could not be read from the source column." -f $candidate.Path, $candidate.Line, $candidate.Rule)
            continue
        }
        $references = @(Get-TextReferences $identifier $candidate.Path)
        $external = @($references | Where-Object {
            $_ -notmatch '^src/UNCAD/[^:]+\.cs:'
        })
        $otherProduction = @($references | Where-Object {
            $_ -match '^src/UNCAD/[^:]+\.cs:'
        })
        Add-Report ("  {0}:{1} [{2}] '{3}': {4} match(es) outside src/UNCAD C# (tests/XAML/JS/scripts/docs/vendor), {5} other production C# match(es)" -f $candidate.Path, $candidate.Line, $candidate.Rule, $identifier, $external.Count, $otherProduction.Count)
        foreach ($hit in ($external | Select-Object -First 3)) {
            Add-Report ("    review: " + $hit)
        }
        if ($external.Count -gt 3) { Add-Report ("    review: ... and {0} more" -f ($external.Count - 3)) }
    }

    Add-Report ''
    Add-Report 'Dynamic entry-point inventory (counts only; never delete by matching usage counts):'
    $commandMethods = Count-GrepLines '\[CommandMethod\(' @('src/UNCAD')
    $xamlEventAttributes = Count-GrepLines '(Click|Command|Loaded|Closing|SelectionChanged|MouseDown|KeyDown|TextChanged|Checked|Unchecked|Drop)="' @('src/UNCAD')
    $reflectionSites = Count-GrepLines '(GetMethod|GetProperty|GetField|GetEvent|GetMember|GetType|Type\.GetType|Activator\.CreateInstance|Assembly\.Load|GetRuntimeProperties|GetRuntimeMethods)\s*\(' @('src/UNCAD')
    $serializerSites = Count-GrepLines '(JavaScriptSerializer|DataContract|DataMember|Serializable|DeserializeObject|JsonConvert)' @('src/UNCAD')
    Add-Report ("  [CommandMethod] declarations: {0}" -f $commandMethods)
    Add-Report ("  XAML event/binding attribute lines: {0}" -f $xamlEventAttributes)
    Add-Report ("  Reflection/activation call-site lines: {0}" -f $reflectionSites)
    Add-Report ("  Serialization call-site lines: {0}" -f $serializerSites)
    Add-Report '  These counts are context only; the candidate cross-check above lists the exact names to review.'

    Add-Report ''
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
