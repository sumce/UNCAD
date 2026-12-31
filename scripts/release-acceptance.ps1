# Promotion binds a clean checkout, the immutable ZIP and a later package test.
# No extraction or execution of package code by the publisher.
function Assert-ReleaseCheckout {
    param([string]$Root, $Manifest)
    $source = $Manifest.source
    $head = & git -C $Root rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $head -ne $source.commit) { throw 'COMMIT_MISMATCH: checkout differs from source.commit.' }
    $status = @(& git -C $Root status --porcelain)
    if ($LASTEXITCODE -ne 0 -or $status.Count) { throw 'SOURCE_DIRTY: a verified clean checkout is required.' }
    $tag = [string]$source.tag
    if ($tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' -or $tag -cne "v$($Manifest.version.label)") {
        throw 'TAG_MISMATCH: expected the D-032 feature tag.'
    }
    $peeled = & git -C $Root rev-parse --verify "refs/tags/$tag^{commit}"
    if ($LASTEXITCODE -ne 0 -or $peeled -ne $source.tagCommit) { throw 'TAG_MISMATCH: feature tag missing or moved.' }
    & git -C $Root merge-base --is-ancestor $peeled $head
    if ($LASTEXITCODE -ne 0) { throw 'TAG_MISMATCH: feature tag is not on this source line.' }
    [xml]$props = [IO.File]::ReadAllText((Join-Path $Root 'src\UNCAD.Version.props'))
    if ($props.Project.PropertyGroup.AssemblyVersion -ne $Manifest.version.full) {
        throw 'VERSION_MISMATCH: source version differs from manifest.'
    }
}

function Assert-ReleaseZip {
    param([byte[]]$Bytes, $Manifest)
    Add-Type -AssemblyName System.IO.Compression
    $prefix = 'bundle/UNCAD.bundle/'
    $files = @{}
    $memory = [IO.MemoryStream]::new($Bytes, $false)
    $archive = [IO.Compression.ZipArchive]::new($memory, [IO.Compression.ZipArchiveMode]::Read)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($entry in $archive.Entries) {
            $path = $entry.FullName.Replace('\', '/')
            if ($path -match '(^/|:|//|(^|/)\.\.?(/|$)|[. ](/|$))') { throw 'Invalid ZIP path.' }
            if (!$path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or $path.EndsWith('/')) { continue }
            $key = $path.Substring($prefix.Length)
            if ($files.ContainsKey($key)) { throw "Duplicate bundle entry $key" }
            $stream = $entry.Open()
            try { $files[$key] = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose() }
            if ($key -in @('checksums.sha256','PackageContents.xml')) {
                $reader = [IO.StreamReader]::new($entry.Open())
                try {
                    if ($key -eq 'checksums.sha256') { $checksums = $reader.ReadToEnd() }
                    else { [xml]$package = $reader.ReadToEnd() }
                } finally { $reader.Dispose() }
            }
        }
        if (!$files.ContainsKey('UNCAD.BatchPlot.dll') -or !$files.ContainsKey('UNCAD.dll') -or $files['UNCAD.dll'] -ne $Manifest.bundle.dllSha256 -or
            !$files.ContainsKey('checksums.sha256') -or $files['checksums.sha256'] -ne $Manifest.bundle.checksumsSha256 -or
            !$files.ContainsKey('PackageContents.xml') -or $package.ApplicationPackage.AppVersion -ne $Manifest.version.full) {
            throw 'Missing or mismatched package version, UNCAD.dll or checksum manifest.'
        }
        $files.Remove('checksums.sha256')
        foreach ($line in ($checksums -split '\r?\n')) {
            if (!$line) { continue }
            if ($line -notmatch '^([a-f0-9]{64})  (.+)$') { throw 'Malformed checksum entry.' }
            $key = $Matches[2].Replace('\', '/')
            if (!$files.ContainsKey($key) -or $files[$key] -ne $Matches[1]) { throw "Unknown, duplicate or changed bundle file $key" }
            $files.Remove($key)
        }
        if ($files.Count) { throw 'Incomplete checksums.sha256 coverage.' }
    } finally {
        $sha.Dispose()
        $archive.Dispose()
        $memory.Dispose()
    }
}

function Get-ReleasePackageCases {
    # One ordered list drives both execution and verification.
    return @(
        'UNCAD_PACKAGE_SELFTEST', 'UNCAD_LINEENTRY_SELFTEST', 'UNCAD_TRACE_SELFTEST',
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
}

function Get-ReleaseUtc {
    param($Value)
    # PowerShell 7 may already have converted a JSON ISO date into a DateTime.
    if ($Value -is [DateTime] -and $Value.Kind -eq [DateTimeKind]::Utc) { return $Value }
    if ([string]$Value -cnotmatch '^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?Z$') { throw 'Expected UTC timestamp.' }
    return [DateTimeOffset]::Parse($Value, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
}

function Get-VerifiedPackageAcceptance {
    param([string]$ZipPath, $Manifest, [string]$ManifestSha256)
    $path = [IO.Path]::ChangeExtension($ZipPath, '.acceptance.json')
    $log = [IO.Path]::ChangeExtension($ZipPath, '.acceptance.log')
    foreach ($file in @($path, $log)) {
        if ([IO.File]::GetAttributes($file) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked acceptance file.' }
    }
    $raw = [IO.File]::ReadAllBytes($path)
    $progress = [IO.File]::ReadAllBytes($log)
    $receipt = [Text.Encoding]::UTF8.GetString($raw).TrimStart([char]0xfeff) | ConvertFrom-Json
    $fields = @{
        kind = 'uncad-package-acceptance'; schemaVersion = '1'; version = $Manifest.version.full
        commit = $Manifest.source.commit; tag = $Manifest.source.tag; tagCommit = $Manifest.source.tagCommit
        manifestSha256 = $ManifestSha256; zipSha256 = $Manifest.artifact.sha256
        dllSha256 = $Manifest.bundle.dllSha256; checksumsSha256 = $Manifest.bundle.checksumsSha256
        progressSha256 = (Get-ReleaseBytesSha256Hex $progress)
    }
    foreach ($key in $fields.Keys) {
        if (!$fields[$key] -or [string]$receipt.$key -ne [string]$fields[$key]) { throw "Acceptance mismatch for $key." }
    }
    $created = Get-ReleaseUtc $Manifest.generatedAtUtc
    $started = Get-ReleaseUtc $receipt.startedAtUtc
    $completed = Get-ReleaseUtc $receipt.completedAtUtc
    if ($started -lt $created -or $completed -lt $started -or $completed -gt [DateTime]::UtcNow) {
        throw 'Stale, out-of-order or future acceptance.'
    }
    $lines = @([Text.Encoding]::UTF8.GetString($progress).TrimStart([char]0xfeff).TrimEnd() -split '\r?\n')
    $cases = @(Get-ReleasePackageCases)
    $n = $cases.Count
    if ($lines.Count -ne ($n + 3) -or $lines[0] -ne "ZIP SHA-256 $($fields.zipSha256)" -or
        $lines[1] -ne "UNCAD $($fields.version) DLL SHA-256 $($fields.dllSha256)" -or
        $lines[-1] -cne "Passed $n/$n") { throw 'Incorrect package identity or incomplete progress.' }
    # test-package.ps1 runs serially and rounds each Stopwatch value to 0.01 s.
    # Allow half a unit per row, including locales that format a decimal comma.
    $minimumSeconds = [decimal]0
    for ($i = 0; $i -lt $n; $i++) {
        if ($lines[$i+2] -cnotmatch ('^PASS ' + $cases[$i] + ' ([0-9]+(?:[.,][0-9]+)?)s$')) {
            throw "Missing or failed package case $($cases[$i])."
        }
        $elapsed = [decimal]::Parse($Matches[1].Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture)
        if ($elapsed -gt 0.005d) { $minimumSeconds += $elapsed - 0.005d }
    }
    if ($minimumSeconds * [TimeSpan]::TicksPerSecond -gt ($completed - $started).Ticks) {
        throw 'Serial package case durations exceed the acceptance window.'
    }
    return [ordered]@{
        sha256 = (Get-ReleaseBytesSha256Hex $raw); progressSha256 = $fields.progressSha256
        startedAtUtc = $started; completedAtUtc = $completed; passed = $n
        dllSha256 = $fields.dllSha256; checksumsSha256 = $fields.checksumsSha256
    }
}
