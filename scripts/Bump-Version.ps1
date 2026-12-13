<#
.SYNOPSIS
Synchronize the stable D-032 version, or verify the current version without writing.
.DESCRIPTION
Patch increments only the fourth component. Feature requires a strictly newer
three-part label. WhatIf validates and previews the complete plan.
A failed write rolls back completed replacements; interrupted transactions retain
their original bytes in .uncad-version-transaction for manual recovery.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][ValidateSet("Patch", "Feature", "Verify")][string]$Kind,
    [string]$Label
)
$ErrorActionPreference = "Stop"
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$stage = Join-Path $root ".uncad-version-transaction"
$utf8 = New-Object Text.UTF8Encoding($false, $true)
$files = [ordered]@{}

function Read-Source([string]$Relative) {
    $path = Join-Path $root $Relative
    $bytes = [IO.File]::ReadAllBytes($path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191
    $offset = if ($bom) { 3 } else { 0 }
    $value = $utf8.GetString($bytes, $offset, $bytes.Length - $offset)
    $files[$Relative] = [pscustomobject]@{ Path = $path; Original = $bytes; Text = $value; Bom = $bom; New = $false }
}
function Get-Field([string]$Relative, [string]$Pattern) {
    $matchesFound = [regex]::Matches($files[$Relative].Text, $Pattern)
    if ($matchesFound.Count -ne 1) { throw "Expected exactly one match in ${Relative}: $Pattern; found $($matchesFound.Count)." }
    return $matchesFound[0].Groups[1].Value
}
function Set-Field([string]$Relative, [string]$Pattern, [string]$Value) {
    $null = Get-Field $Relative $Pattern
    $entry = $files[$Relative]
    $group = [regex]::Match($entry.Text, $Pattern).Groups[1]
    $entry.Text = $entry.Text.Substring(0, $group.Index) + $Value + $entry.Text.Substring($group.Index + $group.Length)
}
function Parse-Version([string]$Value, [int]$Count) {
    $pattern = if ($Count -eq 4) { '^(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){3}$' } else { '^(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}$' }
    if ($Value -cnotmatch $pattern) { throw "Invalid stable version: $Value" }
    foreach ($part in $Value.Split('.')) {
        if ([long]$part -gt 65534) { throw "Assembly version component exceeds 65534: $Value" }
    }
    return [version]$Value
}
function Same-Bytes([byte[]]$Left, [byte[]]$Right) {
    return [Convert]::ToBase64String($Left) -ceq [Convert]::ToBase64String($Right)
}

# A checkout-scoped mutex serializes cooperating bump/verify processes.
# Never delete a stale recovery directory automatically.
$sha256 = [Security.Cryptography.SHA256]::Create()
try {
    $identity = $root
    if ([IO.Path]::DirectorySeparatorChar -eq '\') { $identity = $identity.ToUpperInvariant() }
    $key = [BitConverter]::ToString($sha256.ComputeHash($utf8.GetBytes($identity))).Replace("-", "")
} finally { $sha256.Dispose() }
$mutex = New-Object Threading.Mutex($false, "UNCAD-Version-$key")
$held = $false
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw "Another version operation is running in this checkout." }
    if (Test-Path -LiteralPath $stage) { throw "Interrupted transaction: inspect $stage and recover before retrying." }
    if ($Kind -ne "Feature" -and $Label) { throw "-Label is only valid with Feature." }

    $props = "src/UNCAD.Version.props"
    $metadata = "src/UNCAD/Infra/ProductMetadata.cs"
    $manifest = "bundle/UNCAD.bundle/PackageContents.xml"
    foreach ($path in @($props, $metadata, $manifest)) { Read-Source $path }
    $versionPattern = '<AssemblyVersion>([^<]+)</AssemblyVersion>'
    $labelPattern = '<Version>([^<]+)</Version>'
    $productPattern = 'VersionLabel\s*=\s*"([^"]+)"'
    $datePattern = 'ReleaseDateUtc\s*=\s*"([^"]+)"'
    $appPattern = 'AppVersion="([^"]+)"'
    $current = Get-Field $props $versionPattern
    $currentLabel = Get-Field $props $labelPattern
    $currentVersion = Parse-Version $current 4
    $null = Parse-Version $currentLabel 3
    $null = Get-Field $metadata $datePattern
    if ($currentVersion.ToString(3) -cne $currentLabel -or
        (Get-Field $metadata $productPattern) -cne $currentLabel -or
        (Get-Field $manifest $appPattern) -cne $current -or
        (Get-Field $props '<FileVersion>([^<]+)</FileVersion>') -cne '$(AssemblyVersion)') {
        throw "Version sources disagree; repair the current version before advancing."
    }
    foreach ($project in @("src/UNCAD/UNCAD.csproj", "src/UNCAD.BatchPlot/UNCAD.BatchPlot.csproj")) {
        $projectText = [IO.File]::ReadAllText((Join-Path $root $project))
        if ([regex]::Matches($projectText, '<Import\s+Project="\.\.\\UNCAD\.Version\.props"\s*/>').Count -ne 1 -or
            $projectText -match '<(?:Version|AssemblyVersion|FileVersion)(?:\s|>)') {
            throw "Project must import the shared version without local overrides: $project"
        }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $root "docs/RELEASE-$currentLabel.md") -PathType Leaf)) {
        throw "Missing release note for current stable label: $currentLabel"
    }
    if ($Kind -eq "Verify") {
        Write-Host "Version sources agree: $current"
        return
    }
    $nextLabel = $currentLabel
    if ($Kind -eq "Patch") {
        $nextVersion = "$currentLabel.$($currentVersion.Revision + 1)"
    } else {
        $null = Parse-Version $Label 3
        $nextLabel = $Label
        $nextVersion = "$nextLabel.0"
    }
    $parsedNext = Parse-Version $nextVersion 4
    if ($parsedNext -le $currentVersion) { throw "Version must increase: $current -> $nextVersion" }

    Set-Field $props $versionPattern $nextVersion
    Set-Field $manifest $appPattern $nextVersion
    if ($Kind -eq "Feature") {
        $today = [DateTime]::UtcNow.ToString("yyyy-MM-dd")
        Set-Field $props $labelPattern $nextLabel
        Set-Field $metadata $productPattern $nextLabel
        Set-Field $metadata $datePattern $today
        $relative = "docs/RELEASE-$nextLabel.md"
        $notePath = Join-Path $root $relative
        if (Test-Path -LiteralPath $notePath) { throw "Release note already exists: $notePath" }
        $note = @(
            "# UNCAD Pro $nextLabel", "", "Release candidate date: $today", "",
            "## Changes", "", "(Describe features, affected commands and exclusions.)", "",
            "## Verification", "", "- dotnet test UNCAD.slnx: NOT VERIFIED.",
            "- release.ps1 gates: NOT VERIFIED.", ""
        ) -join [Environment]::NewLine
        $files[$relative] = [pscustomobject]@{ Path = $notePath; Original = $null; Text = $note; Bom = $true; New = $true }
    }
    $plan = @()
    foreach ($relative in $files.Keys) {
        $entry = $files[$relative]
        $encoding = New-Object Text.UTF8Encoding($entry.Bom, $true)
        $bytes = [byte[]]($encoding.GetPreamble() + $encoding.GetBytes($entry.Text))
        if ($entry.New -or -not (Same-Bytes $entry.Original $bytes)) {
            $plan += [pscustomobject]@{ Relative = $relative; Entry = $entry; Bytes = $bytes; Index = $plan.Count }
        }
    }
    Write-Host "Version: $current -> $nextVersion"
    foreach ($item in $plan) { Write-Host "  $($item.Relative)" }
    if (-not $PSCmdlet.ShouldProcess($root, "Apply complete version plan")) { return }

    # Stage all replacements and byte-for-byte originals before touching any source.
    $null = [IO.Directory]::CreateDirectory($stage)
    $applied = @()
    $keepRecovery = $false
    try {
        foreach ($item in $plan) {
            $index = $item.Index
            [IO.File]::WriteAllText((Join-Path $stage "$index.path"), $item.Relative, $utf8)
            [IO.File]::WriteAllBytes((Join-Path $stage "$index.next"), $item.Bytes)
            if (-not $item.Entry.New) {
                [IO.File]::WriteAllBytes((Join-Path $stage "$index.original"), $item.Entry.Original)
            }
        }
        # Recheck snapshots before the first write, and again just before each replace.
        foreach ($item in $plan) {
            if ($item.Entry.New) {
                if (Test-Path -LiteralPath $item.Entry.Path) { throw "File appeared: $($item.Relative)" }
            } elseif (-not (Same-Bytes $item.Entry.Original ([IO.File]::ReadAllBytes($item.Entry.Path)))) {
                throw "File changed during planning: $($item.Relative)"
            }
        }
        foreach ($item in $plan) {
            $index = $item.Index
            $next = Join-Path $stage "$index.next"
            $path = $item.Entry.Path
            if ($item.Entry.New) {
                [IO.File]::Move($next, $path)
            } else {
                if (-not (Same-Bytes $item.Entry.Original ([IO.File]::ReadAllBytes($path)))) {
                    throw "File changed before replacement: $($item.Relative)"
                }
                [IO.File]::Replace($next, $path, (Join-Path $stage "$index.replaced"))
            }
            $applied += $item
        }
    } catch {
        $failure = $_
        for ($i = $applied.Count - 1; $i -ge 0; $i--) {
            $item = $applied[$i]
            try {
                if (-not (Same-Bytes $item.Bytes ([IO.File]::ReadAllBytes($item.Entry.Path)))) {
                    throw "File changed after replacement; refusing to overwrite."
                }
                if ($item.Entry.New) { [IO.File]::Delete($item.Entry.Path) }
                else {
                    $restore = Join-Path $stage "$($item.Index).restore"
                    [IO.File]::WriteAllBytes($restore, $item.Entry.Original)
                    [IO.File]::Replace($restore, $item.Entry.Path, (Join-Path $stage "$($item.Index).rollback"))
                }
            } catch {
                $keepRecovery = $true
                Write-Warning "Rollback failed for $($item.Relative): $_"
            }
        }
        # A failed native replacement can have an ambiguous outcome. Verify all
        # destinations, not just the completed operations, before deleting backups.
        foreach ($item in $plan) {
            try {
                if ($item.Entry.New) {
                    if (Test-Path -LiteralPath $item.Entry.Path) { $keepRecovery = $true }
                } elseif (-not (Same-Bytes $item.Entry.Original ([IO.File]::ReadAllBytes($item.Entry.Path)))) {
                    $keepRecovery = $true
                }
            } catch { $keepRecovery = $true }
        }
        if ($keepRecovery) { throw "Version update failed; recovery files retained at $stage. Original error: $failure" }
        throw $failure
    } finally {
        if (-not $keepRecovery) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }
    if ($Kind -eq "Feature") {
        Write-Host "Complete VersionChangeLog and PROJECT_CONTEXT; run release gates before recording success or tagging."
    } else {
        Write-Host "Patch: reuse existing release note and tag; update PROJECT_CONTEXT with actual validation evidence."
    }
} finally {
    if ($held) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
