# Shared build-once / promote-same-artifact provenance helpers (#36).
#
# Used by release.ps1 (emit the manifest next to the verified ZIP) and by
# tools/publish-release.ps1 (validate the manifest + ZIP before any upload).
# Keep this file PowerShell 5.1 compatible: Windows PowerShell 5.1 is the
# default shell on the release machine and on the self-hosted runner.

. (Join-Path $PSScriptRoot 'release-acceptance.ps1')

function Get-ReleaseGitUserName {
    param([Parameter(Mandatory = $true)][string]$Root)
    # Actions propagates the last native exit code. An unset user.name is
    # normal on hosted runners and must allow the operator fallback.
    & git -C $Root config --get --default= user.name 2>$null
}

function Get-ReleaseSha256Hex {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-ReleaseBytesSha256Hex {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][AllowEmptyCollection()][byte[]]$Bytes)
    $algorithm = [System.Security.Cryptography.SHA256]::Create()
    try {
        return [System.BitConverter]::ToString($algorithm.ComputeHash($Bytes)).
            Replace('-', '').ToLowerInvariant()
    } finally {
        $algorithm.Dispose()
    }
}

function ConvertTo-ReleaseHashtable {
    # ConvertFrom-Json returns PSCustomObject on Windows PowerShell 5.1 (no
    # -AsHashtable). Hashtables keep the validation code identical on 5.1 and 7.
    param($InputObject)
    if ($null -eq $InputObject) { return $null }
    if ($InputObject -is [System.Collections.IDictionary]) {
        $copy = [ordered]@{}
        foreach ($key in @($InputObject.Keys)) {
            $copy[$key] = ConvertTo-ReleaseHashtable $InputObject[$key]
        }
        return $copy
    }
    if ($InputObject -is [System.Management.Automation.PSCustomObject]) {
        $copy = [ordered]@{}
        foreach ($property in $InputObject.PSObject.Properties) {
            $copy[$property.Name] = ConvertTo-ReleaseHashtable $property.Value
        }
        return $copy
    }
    if (($InputObject -is [System.Collections.IEnumerable]) -and ($InputObject -isnot [string])) {
        $items = New-Object System.Collections.ArrayList
        foreach ($item in $InputObject) {
            [void]$items.Add((ConvertTo-ReleaseHashtable $item))
        }
        # Unary comma keeps a single-element array an array through the pipeline.
        return ,$items.ToArray()
    }
    return $InputObject
}

function Get-ReleaseFileEvidence {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Release evidence file is missing: $Path"
    }
    return [ordered]@{
        relativePath = $RelativePath.Replace('\', '/').TrimStart('/')
        sha256 = (Get-ReleaseSha256Hex $Path)
        bytes = [int64](Get-Item -LiteralPath $Path).Length
    }
}

function Get-ReleaseTrxEvidence {
    # Aggregate the real TRX counters produced by the release test run. The
    # caller is responsible for putting the files under the evidence directory.
    param(
        [Parameter(Mandatory = $true)][string]$TrxDirectory,
        [Parameter(Mandatory = $true)][string]$RelativeDirectory
    )
    $files = @(Get-ChildItem -LiteralPath $TrxDirectory -Filter '*.trx' -File -ErrorAction SilentlyContinue |
        Sort-Object Name)
    if ($files.Count -eq 0) {
        throw "Release test evidence is missing: no .trx file was produced under $TrxDirectory."
    }
    $entries = New-Object System.Collections.ArrayList
    $total = 0
    $executed = 0
    $passed = 0
    $failed = 0
    $skipped = 0
    foreach ($file in $files) {
        [xml]$trx = [IO.File]::ReadAllText($file.FullName, [Text.Encoding]::UTF8)
        $counters = $trx.SelectSingleNode(
            "/*[local-name()='TestRun']/*[local-name()='ResultSummary']/*[local-name()='Counters']")
        if ($null -eq $counters) {
            throw "TRX has no ResultSummary/Counters: $($file.Name)"
        }
        $values = @{}
        foreach ($name in @('total', 'executed', 'passed', 'failed', 'notExecuted')) {
            $value = 0
            if (-not [int]::TryParse($counters.GetAttribute($name), [ref]$value)) {
                throw "TRX has a missing or invalid '$name' counter: $($file.Name)"
            }
            $values[$name] = $value
        }
        $total += $values['total']
        $executed += $values['executed']
        $passed += $values['passed']
        $failed += $values['failed']
        $skipped += $values['notExecuted']
        [void]$entries.Add([ordered]@{
                fileName = $file.Name
                relativePath = ($RelativeDirectory.Replace('\', '/').TrimEnd('/') + '/' + $file.Name)
                sha256 = (Get-ReleaseSha256Hex $file.FullName)
                bytes = [int64]$file.Length
            })
    }
    return [ordered]@{
        total = $total
        executed = $executed
        passed = $passed
        failed = $failed
        skipped = $skipped
        trx = $entries.ToArray()
    }
}

function New-ReleaseManifest {
    param(
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$VersionLabel,
        [string]$Suffix = '',
        [Parameter(Mandatory = $true)][string]$Channel,
        [string[]]$Channels = @(),
        [Parameter(Mandatory = $true)]$Source,
        [Parameter(Mandatory = $true)]$Artifact,
        $Bundle,
        [Parameter(Mandatory = $true)]$Toolchain,
        [Parameter(Mandatory = $true)]$Evidence,
        [Parameter(Mandatory = $true)][string]$Operator,
        [string]$OperatorSource = 'unknown',
        [string]$GeneratedAtUtc
    )
    if ([string]::IsNullOrWhiteSpace($GeneratedAtUtc)) {
        $GeneratedAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    return [ordered]@{
        schemaVersion = 1
        kind = 'uncad-pro-release-manifest'
        generatedAtUtc = $GeneratedAtUtc
        channel = $Channel
        channels = @($Channels)
        version = [ordered]@{
            full = $Version
            label = $VersionLabel
            suffix = $Suffix
        }
        source = $Source
        artifact = $Artifact
        bundle = $Bundle
        toolchain = $Toolchain
        evidence = $Evidence
        operator = [ordered]@{
            name = $Operator
            source = $OperatorSource
        }
        # Approval is a publish-time decision: the publisher requires -ApprovedBy
        # and -ApprovalRef and appends them (with the manifest SHA-256 and
        # channel) to the append-only publish record. The build manifest marks
        # the policy so the two halves cannot be confused.
        approval = [ordered]@{
            required = $true
            policy = 'recorded-at-publish'
            approvedBy = $null
            approvalRef = $null
            approvedAtUtc = $null
        }
    }
}

function Read-ReleaseManifest {
    param([Parameter(Mandatory = $true)][string]$Path, [byte[]]$RawBytes)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Release manifest not found: $Path"
    }
    if ($null -eq $RawBytes) { $RawBytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path).Path) }
    $text = [Text.Encoding]::UTF8.GetString($RawBytes).TrimStart([char]0xfeff)
    try {
        $raw = $text | ConvertFrom-Json
    } catch {
        throw "Release manifest is not valid JSON: $Path ($($_.Exception.Message))"
    }
    $manifest = ConvertTo-ReleaseHashtable $raw
    if ($null -eq $manifest) {
        throw "Release manifest is empty: $Path"
    }
    if ([string]$manifest.kind -ne 'uncad-pro-release-manifest') {
        throw "Release manifest kind mismatch: '$($manifest.kind)' (expected 'uncad-pro-release-manifest')."
    }
    if ([string]$manifest.schemaVersion -ne '1') {
        throw "Unsupported release manifest schemaVersion: '$($manifest.schemaVersion)' (expected 1)."
    }
    return $manifest
}

function Write-ReleaseManifestFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)]$Manifest
    )
    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory) -and
        -not (Test-Path -LiteralPath $directory -PathType Container)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    $json = ($Manifest | ConvertTo-Json -Depth 20) + "`r`n"
    [IO.File]::WriteAllText($Path, $json, (New-Object Text.UTF8Encoding($false)))
}

function Get-ReleasePromotionProblems {
    # Returns a list of human-readable problems (empty = manifest is publishable).
    # Prefixes are stable and asserted by scripts/test-release-provenance.ps1:
    #   VERSION_MISMATCH, COMMIT_MISMATCH, SOURCE_DIRTY, CHANNEL_NOT_ALLOWED,
    #   ARTIFACT_NAME_MISMATCH, ARTIFACT_SHA_MISMATCH, ARTIFACT_SIZE_MISMATCH,
    #   PROVENANCE_MISSING, VERIFICATION_NOT_FULL, EVIDENCE_MISSING,
    #   EVIDENCE_MISMATCH.
    param(
        [Parameter(Mandatory = $true)]$Manifest,
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$ExpectedCommit,
        [Parameter(Mandatory = $true)][string]$Channel,
        [Parameter(Mandatory = $true)][string]$ZipPath,
        [Parameter(Mandatory = $true)][string]$ArtifactSha256,
        [Parameter(Mandatory = $true)][int64]$ArtifactBytes,
        [Parameter(Mandatory = $true)][string]$EvidenceRoot,
        [Parameter(Mandatory = $true)][string]$ManifestSha256,
        [Parameter(Mandatory = $true)][byte[]]$ZipBytes,
        [System.Collections.IDictionary]$Record
    )
    $problems = New-Object System.Collections.ArrayList

    # ---- version + D-032 label agreement ----
    $versionSection = $Manifest.version
    if ($null -eq $versionSection) {
        [void]$problems.Add('VERSION_MISMATCH: manifest has no version section.')
    } else {
        $manifestVersion = [string]$versionSection.full
        if ([string]::IsNullOrWhiteSpace($manifestVersion)) {
            [void]$problems.Add('VERSION_MISMATCH: manifest version.full is missing.')
        } else {
            if ($manifestVersion -ne $Version) {
                [void]$problems.Add("VERSION_MISMATCH: requested version '$Version' does not match manifest version.full '$manifestVersion'.")
            }
            if ($manifestVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
                [void]$problems.Add("VERSION_MISMATCH: manifest version.full '$manifestVersion' is not a four-part version (D-032).")
            }
            $label = [string]$versionSection.label
            if ([string]::IsNullOrWhiteSpace($label)) {
                [void]$problems.Add('VERSION_MISMATCH: manifest version.label is missing.')
            } else {
                if ($manifestVersion -ne $label -and -not $manifestVersion.StartsWith($label + '.')) {
                    [void]$problems.Add("VERSION_MISMATCH: manifest version.full '$manifestVersion' does not agree with version.label '$label' (D-032).")
                }
                if ($label -like '*-dev') {
                    [void]$problems.Add("VERSION_MISMATCH: development version '$label' is not publishable to a stable channel (D-039).")
                }
            }
        }
    }

    # ---- source commit ----
    $sourceSection = $Manifest.source
    if ($null -eq $sourceSection) {
        [void]$problems.Add('COMMIT_MISMATCH: manifest has no source section.')
    } else {
        $commit = [string]$sourceSection.commit
        if ($commit -notmatch '^[0-9a-fA-F]{40}$') {
            [void]$problems.Add("COMMIT_MISMATCH: manifest source.commit '$commit' is not a 40-hex commit.")
        } elseif ($ExpectedCommit -notmatch '^[0-9a-fA-F]{40}$') {
            [void]$problems.Add("COMMIT_MISMATCH: expected commit '$ExpectedCommit' is not a 40-hex commit.")
        } elseif ($commit.ToLowerInvariant() -ne $ExpectedCommit.ToLowerInvariant()) {
            [void]$problems.Add("COMMIT_MISMATCH: expected commit '$ExpectedCommit' does not match manifest source.commit '$commit'.")
        }
        if ($sourceSection.dirty -isnot [bool] -or $sourceSection.dirty -or $sourceSection.dirtyCount -ne 0 -or $sourceSection.dirtyPaths.Count) {
            [void]$problems.Add("SOURCE_DIRTY: manifest records dirty=$($sourceSection.dirty); a publishable artifact must be built from a clean committed tree.")
        }
        if ([string]::IsNullOrWhiteSpace([string]$sourceSection.tag)) {
            [void]$problems.Add('PROVENANCE_MISSING: manifest source.tag is missing; a stable release manifest must record its release tag.')
        }
    }

    $feature = $Version -replace '\.[0-9]+$', ''
    if ($Manifest.version.label -cne $feature -or $sourceSection.tag -cne "v$feature" -or
        [string]$sourceSection.tagCommit -notmatch '^[0-9a-f]{40}$') {
        [void]$problems.Add('TAG_MISMATCH: expected exact feature label, D-032 tag and peeled commit.')
    }
    if ($Manifest.channel -ne 'stable' -or $Manifest.toolchain.autoCadReferences -ne 'local') {
        [void]$problems.Add('VERIFICATION_NOT_FULL: stable local references required.')
    }

    # ---- channel eligibility ----
    $supportedChannels = @('website', 'github-release')
    $manifestChannels = @($Manifest.channels)
    if ($supportedChannels -notcontains $Channel) {
        [void]$problems.Add("CHANNEL_NOT_ALLOWED: channel '$Channel' is not supported by this publisher (supported: $($supportedChannels -join ', ')).")
    } elseif ($manifestChannels -notcontains $Channel) {
        [void]$problems.Add("CHANNEL_NOT_ALLOWED: channel '$Channel' is not listed in manifest.channels [$($manifestChannels -join ', ')].")
    }

    # ---- artifact binding ----
    $artifactSection = $Manifest.artifact
    if ($null -eq $artifactSection) {
        [void]$problems.Add('ARTIFACT_SHA_MISMATCH: manifest has no artifact section.')
    } else {
        $zipLeaf = [IO.Path]::GetFileName($ZipPath)
        if ([string]$artifactSection.fileName -ne $zipLeaf) {
            [void]$problems.Add("ARTIFACT_NAME_MISMATCH: ZIP file name '$zipLeaf' does not match manifest artifact.fileName '$($artifactSection.fileName)'.")
        }
        $manifestSha = [string]$artifactSection.sha256
        $computedSha = $ArtifactSha256.ToLowerInvariant()
        if ($manifestSha -notmatch '^[0-9a-f]{64}$') {
            [void]$problems.Add("ARTIFACT_SHA_MISMATCH: manifest artifact.sha256 '$manifestSha' is not a lowercase 64-hex SHA-256.")
        } elseif ($manifestSha -ne $computedSha) {
            [void]$problems.Add("ARTIFACT_SHA_MISMATCH: ZIP SHA-256 '$computedSha' does not match manifest '$manifestSha'.")
        }
        $manifestBytes = [int64]0
        if (-not [int64]::TryParse([string]$artifactSection.bytes, [ref]$manifestBytes)) {
            [void]$problems.Add('ARTIFACT_SIZE_MISMATCH: manifest artifact.bytes is missing or not an integer.')
        } elseif ($manifestBytes -ne $ArtifactBytes) {
            [void]$problems.Add("ARTIFACT_SIZE_MISMATCH: ZIP byte size '$ArtifactBytes' does not match manifest '$manifestBytes'.")
        }
    }

    # ---- bundle + toolchain + operator/timestamp ----
    $bundleSection = $Manifest.bundle
    if ($null -eq $bundleSection -or ([string]$bundleSection.checksumsSha256) -notmatch '^[0-9a-f]{64}$') {
        [void]$problems.Add('PROVENANCE_MISSING: manifest bundle.checksumsSha256 is missing or invalid.')
    }
    $toolchainSection = $Manifest.toolchain
    if ($null -eq $toolchainSection) {
        [void]$problems.Add('PROVENANCE_MISSING: manifest has no toolchain section.')
    } else {
        if ([string]::IsNullOrWhiteSpace([string]$toolchainSection.dotnetSdk)) {
            [void]$problems.Add('PROVENANCE_MISSING: manifest toolchain.dotnetSdk is missing.')
        }
        if ([string]$toolchainSection.configuration -ne 'Release') {
            [void]$problems.Add("PROVENANCE_MISSING: manifest toolchain.configuration is '$($toolchainSection.configuration)' (expected Release).")
        }
        if ([string]$toolchainSection.buildMode -ne 'local') {
            [void]$problems.Add("VERIFICATION_NOT_FULL: manifest toolchain.buildMode is '$($toolchainSection.buildMode)'; only a full local gate build is publishable (package-only CI is a rebuild, not the verified artifact).")
        }
    }
    $operatorSection = $Manifest.operator
    if ($null -eq $operatorSection -or [string]::IsNullOrWhiteSpace([string]$operatorSection.name)) {
        [void]$problems.Add('PROVENANCE_MISSING: manifest operator.name is missing.')
    }
    $generatedAt = [string]$Manifest.generatedAtUtc
    if ([string]::IsNullOrWhiteSpace($generatedAt)) {
        [void]$problems.Add('PROVENANCE_MISSING: manifest generatedAtUtc is missing.')
    } else {
        try { [void][DateTimeOffset]::Parse($generatedAt) }
        catch { [void]$problems.Add("PROVENANCE_MISSING: manifest generatedAtUtc '$generatedAt' is not a valid timestamp.") }
    }

    # ---- evidence: real tests + gates ----
    $evidenceSection = $Manifest.evidence
    if ($null -eq $evidenceSection) {
        [void]$problems.Add('EVIDENCE_MISSING: manifest has no evidence section.')
        return $problems.ToArray()
    }
    if ([string]$evidenceSection.verification -ne 'full') {
        [void]$problems.Add("VERIFICATION_NOT_FULL: evidence.verification is '$($evidenceSection.verification)' (expected 'full'); package-only/CI evidence is not publishable.")
    }

    $tests = $evidenceSection.tests
    if ($null -eq $tests) {
        [void]$problems.Add('EVIDENCE_MISSING: manifest evidence.tests is missing.')
    } else {
        if ([string]$tests.status -ne 'passed') {
            [void]$problems.Add("EVIDENCE_MISSING: tests.status is '$($tests.status)' (expected 'passed').")
        }
        $counts = @{}
        $countsValid = $true
        foreach ($name in @('total', 'executed', 'passed', 'failed', 'skipped')) {
            $value = 0
            if (-not [int]::TryParse([string]$tests.$name, [ref]$value)) {
                [void]$problems.Add("EVIDENCE_MISSING: tests.$name is missing or not an integer.")
                $countsValid = $false
            } else {
                $counts[$name] = $value
            }
        }
        if ($countsValid) {
            if ($counts['total'] -le 0) {
                [void]$problems.Add("EVIDENCE_MISSING: tests.total is $($counts['total']); no executed tests were recorded.")
            }
            if ($counts['failed'] -ne 0) {
                [void]$problems.Add("EVIDENCE_MISSING: tests.failed is $($counts['failed']); a release requires zero failures.")
            }
            if ($counts['skipped'] -ne 0) {
                [void]$problems.Add("EVIDENCE_MISSING: tests.skipped is $($counts['skipped']); skipped tests are not verified evidence.")
            }
            if ($counts['executed'] -ne $counts['total'] -or $counts['passed'] -ne $counts['total']) {
                [void]$problems.Add("EVIDENCE_MISSING: test counts are inconsistent (total=$($counts['total']) executed=$($counts['executed']) passed=$($counts['passed'])).")
            }
        }
        $actualTotal = 0
        $seenTrx = @{}
        $trxEntries = @($tests.trx)
        if ($trxEntries.Count -eq 0) {
            [void]$problems.Add('EVIDENCE_MISSING: tests.trx is empty; TRX result evidence is required.')
        }
        foreach ($entry in $trxEntries) {
            if ($null -eq $entry) {
                [void]$problems.Add('EVIDENCE_MISSING: empty TRX entry.')
                continue
            }
            $relative = [string]$entry.relativePath
            if ([string]::IsNullOrWhiteSpace($relative)) {
                [void]$problems.Add('EVIDENCE_MISSING: a tests.trx entry has no relativePath.')
                continue
            }
            $relativeNormalized = $relative.Replace('/', '\')
            if ([IO.Path]::IsPathRooted($relativeNormalized) -or $relativeNormalized -match '(^|\\)\.\.(\\|$)') {
                [void]$problems.Add("EVIDENCE_MISSING: tests.trx relativePath '$relative' escapes the evidence root.")
                continue
            }
            $fullPath = Join-Path $EvidenceRoot $relativeNormalized
            if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
                [void]$problems.Add("EVIDENCE_MISSING: tests.trx file '$relative' was not found under the evidence root.")
                continue
            }
            try {
                if ($fullPath -notlike '*.trx' -or $seenTrx.ContainsKey($fullPath)) { throw 'Invalid or duplicate TRX.' }
                $seenTrx[$fullPath] = $true
                [xml]$trx = [IO.File]::ReadAllText($fullPath)
                $summary = $trx.SelectSingleNode("/*[local-name()='TestRun']/*[local-name()='ResultSummary']")
                $counter = $summary.SelectSingleNode("*[local-name()='Counters']")
                $count = [int]$counter.GetAttribute('total')
                $results = $trx.SelectNodes("/*[local-name()='TestRun']/*[local-name()='Results']/*[local-name()='UnitTestResult']")
                if ($summary.GetAttribute('outcome') -notin @('Completed','Passed') -or $count -le 0 -or
                    $counter.GetAttribute('passed') -ne "$count" -or $counter.GetAttribute('executed') -ne "$count" -or
                    $counter.GetAttribute('failed') -ne '0' -or $counter.GetAttribute('notExecuted') -ne '0' -or
                    $results.Count -ne $count -or @($results | Where-Object { $_.GetAttribute('outcome') -ne 'Passed' }).Count) {
                    throw 'TRX results are not a complete pass.'
                }
                $actualTotal += $count
            } catch {
                [void]$problems.Add("EVIDENCE_MISMATCH: invalid or failed TRX '$relative'.")
            }
            $expectedSha = [string]$entry.sha256
            $actualSha = Get-ReleaseSha256Hex $fullPath
            if ($expectedSha -notmatch '^[0-9a-f]{64}$' -or $expectedSha -ne $actualSha) {
                [void]$problems.Add("EVIDENCE_MISMATCH: tests.trx file '$relative' SHA-256 '$actualSha' does not match manifest '$expectedSha'.")
            }
            $expectedBytes = [int64]0
            if (-not [int64]::TryParse([string]$entry.bytes, [ref]$expectedBytes) -or
                $expectedBytes -ne [int64]((Get-Item -LiteralPath $fullPath).Length)) {
                [void]$problems.Add("EVIDENCE_MISMATCH: tests.trx file '$relative' byte size does not match manifest.")
            }
        }
        if ($actualTotal -ne $counts['total']) {
            [void]$problems.Add('EVIDENCE_MISMATCH: actual TRX counts differ from manifest.')
        }
    }

    $gates = $evidenceSection.gates
    if ($null -eq $gates) {
        [void]$problems.Add('EVIDENCE_MISSING: manifest evidence.gates is missing.')
        return $problems.ToArray()
    }
    foreach ($gateName in @('perfSmoke', 'migrationSelftest')) {
        $gate = $gates[$gateName]
        if ($null -eq $gate) {
            [void]$problems.Add("EVIDENCE_MISSING: gate '$gateName' is missing from evidence.gates.")
            continue
        }
        $gateStatus = [string]$gate.status
        if ($gateStatus -ne 'passed') {
            [void]$problems.Add("EVIDENCE_MISSING: gate '$gateName' status is '$gateStatus' (expected 'passed'; skipped/not-run gates are not publishable).")
        }
        if ([string]::IsNullOrWhiteSpace([string]$gate.command)) {
            [void]$problems.Add("EVIDENCE_MISSING: gate '$gateName' has no command recorded.")
        }
        $report = $gate.report
        if ($null -eq $report -or [string]::IsNullOrWhiteSpace([string]$report.relativePath)) {
            [void]$problems.Add("EVIDENCE_MISSING: gate '$gateName' has no report evidence.")
            continue
        }
        $reportRelative = ([string]$report.relativePath).Replace('/', '\')
        if ([IO.Path]::IsPathRooted($reportRelative) -or $reportRelative -match '(^|\\)\.\.(\\|$)') {
            [void]$problems.Add("EVIDENCE_MISSING: gate '$gateName' report path '$($report.relativePath)' escapes the evidence root.")
            continue
        }
        $reportPath = Join-Path $EvidenceRoot $reportRelative
        if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) {
            [void]$problems.Add("EVIDENCE_MISSING: gate '$gateName' report '$($report.relativePath)' was not found under the evidence root.")
            continue
        }
        $isPerf = $gateName -eq 'perfSmoke'
        $command = if ($isPerf) { 'UNCAD_PERF_SMOKE' } else { 'UNCAD_MIGRATION_SELFTEST' }
        $verdict = if ($isPerf) { 'VERDICT: PASS' } else { '结论: PASS' }
        $lines = [IO.File]::ReadAllLines($reportPath)
        if ($lines.Count -lt 2 -or !$lines[0].Contains($command) -or $lines[-1].Trim() -cne $verdict -or
            [string]$gate.command -notmatch ('-Command\s+' + $command + '(\s|$)')) {
            [void]$problems.Add("EVIDENCE_MISMATCH: '$gateName' command or final verdict mismatch.")
        }
        $reportSha = [string]$report.sha256
        $actualReportSha = Get-ReleaseSha256Hex $reportPath
        if ($reportSha -notmatch '^[0-9a-f]{64}$' -or $reportSha -ne $actualReportSha) {
            [void]$problems.Add("EVIDENCE_MISMATCH: gate '$gateName' report SHA-256 '$actualReportSha' does not match manifest '$reportSha'.")
        }
        $reportBytes = [int64]0
        if (-not [int64]::TryParse([string]$report.bytes, [ref]$reportBytes) -or
            $reportBytes -ne [int64]((Get-Item -LiteralPath $reportPath).Length)) {
            [void]$problems.Add("EVIDENCE_MISMATCH: gate '$gateName' report byte size does not match manifest.")
        }
    }
    $verifyGate = $gates.verifyPackage
    if ($null -eq $verifyGate) {
        [void]$problems.Add("EVIDENCE_MISSING: gate 'verifyPackage' is missing from evidence.gates.")
    } else {
        if ([string]$verifyGate.status -ne 'passed') {
            [void]$problems.Add("EVIDENCE_MISSING: gate 'verifyPackage' status is '$($verifyGate.status)' (expected 'passed').")
        }
        if ([string]$verifyGate.bundle -ne 'passed' -or [string]$verifyGate.staging -ne 'passed') {
            [void]$problems.Add("EVIDENCE_MISSING: verifyPackage must record bundle=passed and staging=passed (got bundle='$($verifyGate.bundle)', staging='$($verifyGate.staging)').")
        }
        if ($verifyGate.skipAutoCadCheck -isnot [bool] -or $verifyGate.skipAutoCadCheck) {
            [void]$problems.Add('EVIDENCE_MISSING: verifyPackage.skipAutoCadCheck is true (package-only validation is not full verification).')
        }
    }

    try {
        if ($ZipBytes.Length -ne $ArtifactBytes -or (Get-ReleaseBytesSha256Hex $ZipBytes) -ne $ArtifactSha256) {
            throw 'Upload bytes changed.'
        }
        Assert-ReleaseZip $ZipBytes $Manifest
    } catch { [void]$problems.Add("BUNDLE_MISMATCH: $($_.Exception.Message)") }
    try {
        $accepted = Get-VerifiedPackageAcceptance $ZipPath $Manifest $ManifestSha256
        if ($null -ne $Record) { $Record['acceptance'] = $accepted }
    } catch { [void]$problems.Add("ACCEPTANCE_INVALID: $($_.Exception.Message)") }
    return $problems.ToArray()
}

function Assert-ReleasePromotionValid {
    param(
        [Parameter(Mandatory = $true)]$Manifest,
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$ExpectedCommit,
        [Parameter(Mandatory = $true)][string]$Channel,
        [Parameter(Mandatory = $true)][string]$ZipPath,
        [Parameter(Mandatory = $true)][string]$ArtifactSha256,
        [Parameter(Mandatory = $true)][int64]$ArtifactBytes,
        [Parameter(Mandatory = $true)][string]$EvidenceRoot,
        [Parameter(Mandatory = $true)][string]$ManifestSha256,
        [Parameter(Mandatory = $true)][byte[]]$ZipBytes,
        [System.Collections.IDictionary]$Record
    )
    $problems = @(Get-ReleasePromotionProblems @PSBoundParameters)
    if ($problems.Count -gt 0) {
        $lines = ($problems | ForEach-Object { ' - ' + $_ }) -join "`n"
        throw ("Release manifest validation failed ($($problems.Count) problem(s)):`n$lines")
    }
}
