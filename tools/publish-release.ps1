# 把经过完整门禁验证的安装包发布到服务端（安装包托管 + 标记为最新版本）。
#
# 为什么需要它：Release.DownloadUrl 一开始只是外部 URL 字符串，服务器上从未托管过
# 安装包 —— 「打包好了」却没有任何用户能下载。现在安装包由服务端自己托管
# （/api/releases/{version}/download），本脚本负责上传并标记最新版本，
# 服务端会自动把上一个「最新版本」降级（IsLatest 是排他标记）。
#
# #36 起本脚本只接受带发布清单（release manifest）的产物：
#   - release.ps1 在同目录写出 <zip>.manifest.json：源 commit、四段版本、ZIP
#     SHA-256/字节数、真实测试/门禁证据、工具链、渠道、操作者与时间；
#   - 需要 test-package.ps1 -ManifestPath 生成同名 .acceptance.json 与 .acceptance.log。
#   - 上传前校验清单与 ZIP 逐项一致（版本、commit、SHA-256、字节数、证据文件），
#     拒绝证据缺失/不匹配、拒绝同版本无记录覆盖（相同哈希幂等重发或显式
#     -AllowReplaceExisting 且必须先把旧产物归档）。
#   - 上传/下载校验/切换 latest 分步执行：任何校验失败都不会切换官网 latest；
#     切换后的最新版本回读失败会尝试回滚到上一个 latest。
#
# 用法（正式发布，需要管理员密码）：
#   $env:UNCAD_ADMIN_PASSWORD = '<管理员密码>'
#   .\tools\publish-release.ps1 -Version 3.9.0.2 `
#       -ZipPath artifacts\Pro\UNCAD-Pro-v3.9.0.2.zip `
#       -NotesPath docs\releases\RELEASE-3.9.0.md `
#       -ExpectedCommit <发布 commit> `
#       -ApprovedBy <维护者> -ApprovalRef <issue/decision 链接或编号>
#
#   # 只上传、不改「最新版本」标记
#   .\tools\publish-release.ps1 -Version 3.9.0.2 -ZipPath ... -NoLatest
#
#   # 发布清单默认取 ZIP 同目录下的 <zip 基名>.manifest.json，可用 -ManifestPath 覆盖。
#   # 证据文件（TRX、PERF/MIGRATION 报告）默认相对清单所在目录解析，可用 -EvidenceRoot 覆盖。
#
# 本地/staging 模拟（不联网、不需要密码、不发布任何真实渠道）：
#   .\tools\publish-release.ps1 -Version 3.9.0.2 `
#       -ZipPath artifacts\Pro\UNCAD-Pro-v3.9.0.2.zip `
#       -ExpectedCommit <commit> -ApprovedBy <name> -ApprovalRef <ref> `
#       -Simulate -SimStateRoot <本地状态目录>
#
#   -Simulate 在 <SimStateRoot> 下模拟服务端 releases.json、packages/、history/
#   与只追加的 publish-history.jsonl；-SimulateFailureAt Upload|Enable|Download|
#   Latest|LatestVerify 仅用于脚本测试，证明失败不会切换 latest、切换后回读失败
#   会回滚。
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$ZipPath,
    [string]$ManifestPath,
    [string]$BaseUrl = 'https://uncad.aosa.me',
    [string]$Identifier = 'admin',
    [string]$Password,
    [string]$NotesPath,
    [switch]$NoLatest,
    [string]$ExpectedCommit,
    [ValidateSet('website', 'github-release')][string]$Channel = 'website',
    [string]$ApprovedBy,
    [string]$ApprovalRef,
    [string]$Operator,
    [string]$LedgerPath,
    [string]$EvidenceRoot,
    [string]$HistoryRoot,
    [switch]$AllowReplaceExisting,
    [switch]$Simulate,
    [string]$SimStateRoot,
    [ValidateSet('None', 'Upload', 'Enable', 'Download', 'Latest', 'LatestVerify')]
    [string]$SimulateFailureAt = 'None'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\release-provenance.ps1')

if ($Simulate) {
    if ([string]::IsNullOrWhiteSpace($SimStateRoot)) {
        throw '-Simulate 需要 -SimStateRoot 指定本地模拟状态目录。'
    }
    $stateRootFull = [IO.Path]::GetFullPath($SimStateRoot)
    if (-not (Test-Path -LiteralPath $stateRootFull -PathType Container)) {
        New-Item -ItemType Directory -Path $stateRootFull -Force | Out-Null
    }
} elseif (-not [string]::IsNullOrWhiteSpace($SimStateRoot)) {
    throw '-SimStateRoot 只能与 -Simulate 一起使用。'
}
if ($SimulateFailureAt -ne 'None' -and -not $Simulate) {
    throw '-SimulateFailureAt 只能与 -Simulate 一起使用；正式发布不接受人为失败注入。'
}

if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) { throw "找不到安装包：$ZipPath" }
$zipFull = (Resolve-Path -LiteralPath $ZipPath).Path
$zipLeaf = [IO.Path]::GetFileName($zipFull)
if ([string]::IsNullOrWhiteSpace($ManifestPath)) {
    $ManifestPath = [IO.Path]::ChangeExtension($zipFull, '.manifest.json')
}
if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
    throw "找不到发布清单：$ManifestPath（release.ps1 应与 ZIP 一起产出 <zip>.manifest.json；可用 -ManifestPath 指定）。"
}
$manifestFull = (Resolve-Path -LiteralPath $ManifestPath).Path
$manifestLeaf = [IO.Path]::GetFileName($manifestFull)
$manifestDirectory = Split-Path -Parent $manifestFull
if ([string]::IsNullOrWhiteSpace($EvidenceRoot)) {
    $EvidenceRoot = $manifestDirectory
} else {
    if (-not (Test-Path -LiteralPath $EvidenceRoot -PathType Container)) {
        throw "证据目录不存在：$EvidenceRoot"
    }
    $EvidenceRoot = (Resolve-Path -LiteralPath $EvidenceRoot).Path
}

# Read the artifact once: the SHA-256 we validate is the exact byte array we upload.
$artifactRaw = [IO.File]::ReadAllBytes($zipFull)
$artifactSha = Get-ReleaseBytesSha256Hex -Bytes $artifactRaw
$artifactBytes = [int64]$artifactRaw.Length
$manifestRaw = [IO.File]::ReadAllBytes($manifestFull)
$manifestSha = Get-ReleaseBytesSha256Hex -Bytes $manifestRaw
$manifestBytes = [int64]$manifestRaw.Length
$manifestText = [Text.Encoding]::UTF8.GetString($manifestRaw)

if ([string]::IsNullOrWhiteSpace($ExpectedCommit)) {
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $gitCommit = & git -C $root rev-parse HEAD 2>$null
        $gitExit = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previousEap
    }
    if ($gitExit -ne 0 -or [string]::IsNullOrWhiteSpace($gitCommit)) {
        throw '无法确定发布提交：请用 -ExpectedCommit 传入清单记录的源 commit，或在与清单一致的 git checkout 中运行。'
    }
    $ExpectedCommit = ([string]$gitCommit).Trim()
}
if ([string]::IsNullOrWhiteSpace($Operator)) { $Operator = $env:UNCAD_OPERATOR }
if ([string]::IsNullOrWhiteSpace($Operator)) { $Operator = [Environment]::UserName }
if ([string]::IsNullOrWhiteSpace($ApprovedBy)) { $ApprovedBy = $env:UNCAD_RELEASE_APPROVED_BY }
if ([string]::IsNullOrWhiteSpace($ApprovalRef)) { $ApprovalRef = $env:UNCAD_RELEASE_APPROVAL_REF }

# Ledger / history locations.
if ($Simulate) {
    if ([string]::IsNullOrWhiteSpace($LedgerPath)) {
        $LedgerPath = Join-Path $stateRootFull 'publish-history.jsonl'
    }
    if ([string]::IsNullOrWhiteSpace($HistoryRoot)) {
        $HistoryRoot = Join-Path $stateRootFull 'history'
    }
} else {
    if ([string]::IsNullOrWhiteSpace($LedgerPath)) {
        $LedgerPath = Join-Path (Join-Path $root 'artifacts\Pro') 'publish-history.jsonl'
    }
    if ([string]::IsNullOrWhiteSpace($HistoryRoot)) {
        $HistoryRoot = Join-Path (Join-Path $root 'artifacts\Pro') 'history'
    }
}
$LedgerPath = [IO.Path]::GetFullPath($LedgerPath)
$HistoryRoot = [IO.Path]::GetFullPath($HistoryRoot)

$script:SimulateMode = [bool]$Simulate
$script:SimStateRoot = if ($Simulate) { $stateRootFull } else { $null }
$script:SimStatePath = if ($Simulate) { Join-Path $stateRootFull 'releases.json' } else { $null }
$script:SimState = $null
$script:HistoryRoot = $HistoryRoot
$script:BaseUrl = $BaseUrl.TrimEnd('/')
$script:Identifier = $Identifier
$script:Password = $Password
$script:SimFailureAt = $SimulateFailureAt
$script:DownloadClient = $null
$script:HttpClient = $null

function New-SimState {
    return [ordered]@{
        schemaVersion = 1
        nextId = 1
        items = @()
        github = [ordered]@{ releases = [ordered]@{} }
        simulate = [ordered]@{
            failureAt = 'None'
            latestVerifyInjected = $false
            staleLatestVersion = $null
            staleLatestSha256 = $null
        }
    }
}

function Save-SimState {
    $json = ($script:SimState | ConvertTo-Json -Depth 20) + "`r`n"
    [IO.File]::WriteAllText($script:SimStatePath, $json, (New-Object Text.UTF8Encoding($false)))
}

function Add-PublishLedgerRecord {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)]$Record
    )
    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory) -and
        -not (Test-Path -LiteralPath $directory -PathType Container)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    $line = ($Record | ConvertTo-Json -Depth 14 -Compress) + "`n"
    [IO.File]::AppendAllText($Path, $line, (New-Object Text.UTF8Encoding($false)))
}

function Get-SimLatestRow {
    # Mirrors the server: an explicitly-latest enabled row with a package wins;
    # otherwise the newest enabled row with a package is the fallback.
    $state = $script:SimState
    $candidates = @($state['items'] | Where-Object { $_['isEnabled'] -eq $true })
    $selected = $null
    foreach ($candidate in $candidates) {
        if ($candidate['isLatest'] -eq $true) {
            $packagePath = Join-Path (Join-Path (Join-Path $script:SimStateRoot 'packages') ([string]$candidate['version'])) 'package.zip'
            if (Test-Path -LiteralPath $packagePath -PathType Leaf) {
                $selected = $candidate
                break
            }
        }
    }
    if ($null -eq $selected) {
        $ordered = @($candidates | Sort-Object -Property `
                @{ Expression = { [string]$_['publishedUtc'] }; Descending = $true },
                @{ Expression = { [int]$_['id'] }; Descending = $true })
        foreach ($candidate in $ordered) {
            $packagePath = Join-Path (Join-Path (Join-Path $script:SimStateRoot 'packages') ([string]$candidate['version'])) 'package.zip'
            if (Test-Path -LiteralPath $packagePath -PathType Leaf) {
                $selected = $candidate
                break
            }
        }
    }
    return $selected
}

function Invoke-SimApi {
    param([string]$Path, [string]$Method = 'GET', $Json, [byte[]]$Raw, [string]$ContentType)
    $state = $script:SimState
    $failureAt = [string]$state['simulate']['failureAt']
    $methodUpper = $Method.ToUpperInvariant()
    $now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')

    if ($methodUpper -eq 'POST' -and $Path -eq '/api/auth/login') {
        return @{ Status = 200; Text = '{"ok":true}'; Data = [ordered]@{ ok = $true } }
    }
    if ($methodUpper -eq 'GET' -and $Path -match '^/api/admin/releases(\?.*)?$') {
        $items = @($state['items'])
        return @{ Status = 200; Text = ''; Data = [ordered]@{ total = $items.Count; page = 1; pageSize = $items.Count; items = $items } }
    }
    if ($methodUpper -eq 'PUT' -and $Path -match '^/api/admin/releases/([^/]+)/package$') {
        if ($failureAt -eq 'Upload') { throw 'Simulated upload failure (SimulateFailureAt=Upload).' }
        $version = [Uri]::UnescapeDataString($Matches[1])
        $sha = Get-ReleaseBytesSha256Hex -Bytes $Raw
        $bytes = [int64]$Raw.Length
        $row = @($state['items'] | Where-Object { [string]$_['version'] -eq $version }) | Select-Object -First 1
        $created = $false
        if ($null -eq $row) {
            $created = $true
            $row = [ordered]@{
                id = [int]$state['nextId']; version = $version; notes = ''
                downloadUrl = ''; sha256 = ''; isLatest = $false; isEnabled = $true
                publishedUtc = $now
            }
            $state['nextId'] = [int]$state['nextId'] + 1
            $state['items'] = @($state['items']) + @($row)
        }
        $packageDir = Join-Path (Join-Path $script:SimStateRoot 'packages') $version
        if (-not (Test-Path -LiteralPath $packageDir -PathType Container)) {
            New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
        }
        [IO.File]::WriteAllBytes((Join-Path $packageDir 'package.zip'), $Raw)
        $row['sha256'] = $sha
        $row['downloadUrl'] = "/api/releases/$version/download"
        Save-SimState
        return @{
            Status = 200; Text = ''
            Data = [ordered]@{ ok = $true; version = $version; sizeBytes = $bytes; sha256 = $sha; downloadUrl = $row['downloadUrl']; created = $created }
        }
    }
    if ($methodUpper -eq 'PUT' -and $Path -match '^/api/admin/releases/(\d+)$') {
        $id = [int]$Matches[1]
        $row = @($state['items'] | Where-Object { [int]$_['id'] -eq $id }) | Select-Object -First 1
        if ($null -eq $row) { throw "Simulated admin update failed: release id $id not found (HTTP 404)." }
        $isDictionary = $Json -is [System.Collections.IDictionary]
        $wantsLatest = $isDictionary -and $Json.Contains('isLatest') -and ($Json['isLatest'] -eq $true)
        $wantsEnabled = $isDictionary -and $Json.Contains('isEnabled') -and ($Json['isEnabled'] -eq $true)
        if ($failureAt -eq 'Enable' -and $wantsEnabled -and -not $wantsLatest) {
            throw 'Simulated enable failure (SimulateFailureAt=Enable).'
        }
        if ($failureAt -eq 'Latest' -and $wantsLatest) {
            throw 'Simulated latest-switch failure (SimulateFailureAt=Latest).'
        }
        $previousLatest = @($state['items'] | Where-Object { $_['isLatest'] -eq $true }) | Select-Object -First 1
        $demoted = 0
        if ($wantsLatest) {
            foreach ($other in @($state['items'])) {
                if ([int]$other['id'] -ne $id -and $other['isLatest'] -eq $true) {
                    $other['isLatest'] = $false
                    $demoted++
                }
            }
            $row['isLatest'] = $true
            # Arm the one-shot stale read only once per publish run; a rollback
            # promotion must not re-arm it or the rollback verification could
            # never observe the restored latest.
            if (-not [bool]$state['simulate']['latestVerifyInjected']) {
                $state['simulate']['staleLatestVersion'] = if ($null -ne $previousLatest -and [int]$previousLatest['id'] -ne $id) { [string]$previousLatest['version'] } else { $null }
                $state['simulate']['staleLatestSha256'] = if ($null -ne $previousLatest -and [int]$previousLatest['id'] -ne $id) { [string]$previousLatest['sha256'] } else { $null }
                $state['simulate']['latestVerifyInjected'] = $false
            }
        }
        if ($isDictionary) {
            if ($Json.Contains('isEnabled')) { $row['isEnabled'] = [bool]$Json['isEnabled'] }
            if ($Json.Contains('isLatest') -and ($Json['isLatest'] -eq $false)) { $row['isLatest'] = $false }
            if ($Json.Contains('notes') -and $null -ne $Json['notes']) { $row['notes'] = [string]$Json['notes'] }
        }
        Save-SimState
        return @{
            Status = 200; Text = ''
            Data = [ordered]@{ ok = $true; demoted = $demoted; changed = 1; item = $row }
        }
    }
    if ($methodUpper -eq 'GET' -and $Path -eq '/api/releases/latest') {
        $staleVersion = [string]$state['simulate']['staleLatestVersion']
        if ($failureAt -eq 'LatestVerify' -and -not [bool]$state['simulate']['latestVerifyInjected'] -and
            -not [string]::IsNullOrWhiteSpace($staleVersion)) {
            $state['simulate']['latestVerifyInjected'] = $true
            Save-SimState
            $staleRow = @($state['items'] | Where-Object { [string]$_['version'] -eq $staleVersion }) | Select-Object -First 1
            $staleSha = if ($null -ne $staleRow) { [string]$staleRow['sha256'] } else { [string]$state['simulate']['staleLatestSha256'] }
            return @{
                Status = 200; Text = ''
                Data = [ordered]@{
                    version = $staleVersion; notes = ''; sha256 = $staleSha
                    sizeBytes = 0; publishedUtc = ''; downloadUrl = "/api/releases/$staleVersion/download"
                }
            }
        }
        $selected = Get-SimLatestRow
        if ($null -eq $selected) { throw 'Simulated /api/releases/latest: no enabled release with a package (HTTP 404).' }
        $packagePath = Join-Path (Join-Path (Join-Path $script:SimStateRoot 'packages') ([string]$selected['version'])) 'package.zip'
        $packageBytes = [IO.File]::ReadAllBytes($packagePath)
        return @{
            Status = 200; Text = ''
            Data = [ordered]@{
                version = [string]$selected['version']; notes = [string]$selected['notes']
                sha256 = (Get-ReleaseBytesSha256Hex -Bytes $packageBytes); sizeBytes = [int64]$packageBytes.Length
                publishedUtc = [string]$selected['publishedUtc']; downloadUrl = "/api/releases/$($selected['version'])/download"
            }
        }
    }
    throw "Unsupported simulated API call: $Method $Path"
}

function Invoke-SimDownload {
    param([Parameter(Mandatory = $true)][string]$Version)
    $state = $script:SimState
    if ([string]$state['simulate']['failureAt'] -eq 'Download') {
        throw 'Simulated download verification failure (SimulateFailureAt=Download).'
    }
    $row = @($state['items'] | Where-Object { [string]$_['version'] -eq $Version }) | Select-Object -First 1
    if ($null -eq $row) { throw "Simulated download failed: version $Version not found (HTTP 404)." }
    if ($row['isEnabled'] -ne $true) { throw "Simulated download failed: version $Version is disabled (HTTP 403)." }
    $packagePath = Join-Path (Join-Path (Join-Path $script:SimStateRoot 'packages') $Version) 'package.zip'
    if (-not (Test-Path -LiteralPath $packagePath -PathType Leaf)) {
        throw "Simulated download failed: package for $Version is missing (HTTP 404)."
    }
    return [IO.File]::ReadAllBytes($packagePath)
}

function Initialize-HttpClients {
    if ($null -ne $script:HttpClient) { return }
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.CookieContainer = New-Object System.Net.CookieContainer
    $handler.UseCookies = $true
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.BaseAddress = [Uri]$script:BaseUrl
    $client.Timeout = [TimeSpan]::FromMinutes(10)
    $script:HttpClient = $client
    $script:DownloadClient = New-Object System.Net.Http.HttpClient
    $script:DownloadClient.Timeout = [TimeSpan]::FromMinutes(10)
}

# Real HTTP backend (existing server protocol, with paged release listing and
# pre-switch download verification).
function Send-Api {
    param([string]$Path, [string]$Method = 'GET', $Json, [byte[]]$Raw, [string]$ContentType)
    # 用 HttpClient 而不是 Invoke-WebRequest：部分环境下 IWR 会退回 IE 引擎并报
    # 「Windows PowerShell 处于非交互模式」，而发布脚本需要能无人值守跑。
    Initialize-HttpClients
    $request = New-Object System.Net.Http.HttpRequestMessage(
        (New-Object System.Net.Http.HttpMethod($Method)), $Path)
    if ($Raw) {
        $request.Content = New-Object System.Net.Http.ByteArrayContent -ArgumentList @(, $Raw)
        $request.Content.Headers.ContentType =
            [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse($ContentType)
    } elseif ($null -ne $Json) {
        $request.Content = New-Object System.Net.Http.StringContent(
            ($Json | ConvertTo-Json -Compress), [System.Text.Encoding]::UTF8, 'application/json')
    }
    $response = $script:HttpClient.SendAsync($request).GetAwaiter().GetResult()
    $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $data = $null
    if ($text) { try { $data = $text | ConvertFrom-Json } catch { } }
    if (-not $response.IsSuccessStatusCode) {
        throw ("{0} {1} 失败：HTTP {2} {3}" -f $Method, $Path,
            [int]$response.StatusCode, $text)
    }
    return @{ Status = [int]$response.StatusCode; Text = $text; Data = $data }
}

function Invoke-Api {
    param([string]$Path, [string]$Method = 'GET', $Json, [byte[]]$Raw, [string]$ContentType)
    if ($script:SimulateMode) {
        return Invoke-SimApi -Path $Path -Method $Method -Json $Json -Raw $Raw -ContentType $ContentType
    }
    return Send-Api -Path $Path -Method $Method -Json $Json -Raw $Raw -ContentType $ContentType
}

function Get-ReleaseArtifactBytes {
    param([Parameter(Mandatory = $true)][string]$TargetVersion)
    if ($script:SimulateMode) {
        return Invoke-SimDownload -Version $TargetVersion
    }
    Initialize-HttpClients
    $url = $script:BaseUrl + '/api/releases/' + $TargetVersion + '/download'
    return $script:DownloadClient.GetByteArrayAsync($url).GetAwaiter().GetResult()
}

function Get-AllReleaseRows {
    $rows = New-Object System.Collections.ArrayList
    $page = 1
    $pageSize = 100
    while ($true) {
        $response = Invoke-Api -Path ("/api/admin/releases?page={0}&pageSize={1}" -f $page, $pageSize)
        $data = ConvertTo-ReleaseHashtable $response.Data
        $pageItems = @($data.items)
        foreach ($item in $pageItems) { [void]$rows.Add($item) }
        $total = 0
        if ($null -ne $data.total) { $total = [int]$data.total }
        if ($pageItems.Count -eq 0 -or $rows.Count -ge $total) { break }
        $page++
        if ($page -gt 100) { throw '服务端版本列表分页超过 100 页，拒绝继续。' }
    }
    return $rows.ToArray()
}

# Initialize local simulation state before any API call.
if ($Simulate) {
    if (Test-Path -LiteralPath $script:SimStatePath -PathType Leaf) {
        $rawState = [IO.File]::ReadAllText($script:SimStatePath, [Text.Encoding]::UTF8)
        $script:SimState = ConvertTo-ReleaseHashtable ($rawState | ConvertFrom-Json)
    }
    if ($null -eq $script:SimState) { $script:SimState = New-SimState }
    $script:SimState['items'] = @($script:SimState['items'])
    if ($null -eq $script:SimState['github']) { $script:SimState['github'] = [ordered]@{ releases = [ordered]@{} } }
    if ($null -eq $script:SimState['github']['releases']) { $script:SimState['github']['releases'] = [ordered]@{} }
    if ($null -eq $script:SimState['simulate']) { $script:SimState['simulate'] = [ordered]@{} }
    $script:SimState['simulate']['failureAt'] = $SimulateFailureAt
    $script:SimState['simulate']['latestVerifyInjected'] = $false
    Save-SimState
}

# Publish record (append-only JSONL). Failure records are best-effort; the
# published record is the durable trail of what went to which channel.
$approvedAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$operatorSource = 'os-user'
if ($PSBoundParameters.ContainsKey('Operator')) {
    $operatorSource = 'param'
} elseif (-not [string]::IsNullOrWhiteSpace($env:UNCAD_OPERATOR)) {
    $operatorSource = 'env:UNCAD_OPERATOR'
}
$approvalSource = 'param'
if (-not $PSBoundParameters.ContainsKey('ApprovedBy') -and -not [string]::IsNullOrWhiteSpace($env:UNCAD_RELEASE_APPROVED_BY)) {
    $approvalSource = 'env:UNCAD_RELEASE_APPROVED_BY'
}
$record = [ordered]@{
    schemaVersion = 1
    kind = 'uncad-pro-publish-record'
    recordedAtUtc = $approvedAtUtc
    result = 'unknown'
    phase = 'preflight'
    channel = $Channel
    requestedVersion = $Version
    version = $null
    source = $null
    artifact = [ordered]@{ fileName = $zipLeaf; sha256 = $artifactSha; bytes = $artifactBytes }
    manifest = [ordered]@{ fileName = $manifestLeaf; sha256 = $manifestSha; bytes = $manifestBytes }
    operator = [ordered]@{ name = $Operator; source = $operatorSource }
    approval = [ordered]@{ approvedBy = $ApprovedBy; approvalRef = $ApprovalRef; approvedAtUtc = $approvedAtUtc; source = $approvalSource }
    idempotent = $false
    replacedPrevious = $null
    previousLatest = $null
    latestAfter = $null
    latestChanged = $false
    error = $null
}
$phase = 'preflight'

try {
    # ---- preflight: manifest + artifact + evidence + approval (no network) ----
    $manifest = Read-ReleaseManifest -Path $manifestFull -RawBytes $manifestRaw
    $record['version'] = [ordered]@{
        full = [string]$manifest['version']['full']
        label = [string]$manifest['version']['label']
    }
    $record['source'] = [ordered]@{
        commit = [string]$manifest['source']['commit']
        tag = [string]$manifest['source']['tag']
        tagCommit = [string]$manifest['source']['tagCommit']
    }
    $problems = @(Get-ReleasePromotionProblems `
            -Manifest $manifest -Version $Version -ExpectedCommit $ExpectedCommit `
            -Channel $Channel -ZipPath $zipFull -ArtifactSha256 $artifactSha `
            -ArtifactBytes $artifactBytes -EvidenceRoot $EvidenceRoot `
            -ZipBytes $artifactRaw -ManifestSha256 $manifestSha -Record $record)
    if ([string]::IsNullOrWhiteSpace($ApprovedBy)) {
        $problems += 'APPROVAL_MISSING: -ApprovedBy（或 UNCAD_RELEASE_APPROVED_BY）必须记录批准发布的维护者。'
    }
    if ([string]::IsNullOrWhiteSpace($ApprovalRef)) {
        $problems += 'APPROVAL_MISSING: -ApprovalRef（或 UNCAD_RELEASE_APPROVAL_REF）必须记录批准依据（issue/decision/验收记录）。'
    }
    if ($problems.Count -gt 0) {
        $lines = ($problems | ForEach-Object { ' - ' + $_ }) -join "`n"
        throw ("Release publish preflight failed ($($problems.Count) problem(s)):`n$lines")
    }
    Write-Host ("清单校验通过：version={0} commit={1} channel={2}" -f $Version, $ExpectedCommit, $Channel)
    Write-Host ("  产物：{0}  {1:N2} MB  SHA-256={2}" -f $zipLeaf, ($artifactBytes / 1MB), $artifactSha)
    Write-Host ("  清单：{0}  SHA-256={1}" -f $manifestLeaf, $manifestSha)

    # Read release notes before any network call so a bad path cannot affect the site.
    $notes = $null
    if ($NotesPath) {
        if (-not (Test-Path -LiteralPath $NotesPath -PathType Leaf)) { throw "找不到发布说明：$NotesPath" }
        # 必须显式按 UTF-8 读：Windows PowerShell 5.1 的 Get-Content 默认用 ANSI，
        # 会把 UTF-8 的中文读成乱码并原样存进服务端（已踩过）。
        $notes = [IO.File]::ReadAllText(
            (Resolve-Path -LiteralPath $NotesPath).Path,
            [System.Text.Encoding]::UTF8).Trim()
        if ($notes.Length -gt 4000) { $notes = $notes.Substring(0, 4000) }
    }

    # ---- github-release channel ----
    if ($Channel -eq 'github-release') {
        if (-not $Simulate) {
            throw "CHANNEL_NOT_AUTOMATED: GitHub Release 仅支持本地模拟。正式上传已阻断。"
        }
        $phase = 'github-release'
        $tag = [string]$manifest['source']['tag']
        $githubRoot = $script:SimState['github']['releases']
        if (-not $githubRoot.Contains($tag)) { $githubRoot[$tag] = [ordered]@{ assets = [ordered]@{} } }
        if (-not $githubRoot[$tag].Contains('assets')) { $githubRoot[$tag]['assets'] = [ordered]@{} }
        $assets = $githubRoot[$tag]['assets']
        foreach ($key in $assets.Keys) {
            if ($key -ne $zipLeaf -and $key -like '*.zip' -and $assets[$key].version -eq $Version) {
                throw "SAME_VERSION_CONFLICT: version $Version already recorded under another asset name."
            }
        }
        $existingAsset = if ($assets.Contains($zipLeaf)) { $assets[$zipLeaf] } else { $null }
        $idempotent = $false
        if ($null -ne $existingAsset) {
            $existingSha = [string]$existingAsset['sha256']
            if ($existingSha -eq $artifactSha -and [int64]$existingAsset['bytes'] -eq $artifactBytes) {
                $idempotent = $true
            } elseif (-not $AllowReplaceExisting) {
                throw ("SAME_VERSION_CONFLICT: channel 'github-release' tag {0} already has asset '{1}' (sha={2}); refusing silent overwrite of manifest sha={3}; pass -AllowReplaceExisting with an explicit approval reference." -f $tag, $zipLeaf, $existingSha, $artifactSha)
            } else {
                $phase = 'archive-existing'
                $stored = [string]$existingAsset['storePath']
                if ([string]::IsNullOrWhiteSpace($stored) -or -not (Test-Path -LiteralPath $stored -PathType Leaf)) {
                    throw "无法归档既有 GitHub Release 资产 '$zipLeaf'：找不到其存档字节，拒绝 -AllowReplaceExisting。"
                }
                $oldBytes = [IO.File]::ReadAllBytes($stored)
                $oldSha = Get-ReleaseBytesSha256Hex -Bytes $oldBytes
                if ($oldSha -ne $existingSha) {
                    throw "既有 GitHub Release 资产 '$zipLeaf' 的 SHA-256 '$oldSha' 与记录 '$existingSha' 不一致，拒绝覆盖。"
                }
                $archiveDir = Join-Path (Join-Path $script:HistoryRoot $tag) $oldSha
                if (-not (Test-Path -LiteralPath $archiveDir -PathType Container)) {
                    New-Item -ItemType Directory -Path $archiveDir -Force | Out-Null
                }
                $archivePath = Join-Path $archiveDir $zipLeaf
                [IO.File]::WriteAllBytes($archivePath, $oldBytes)
                if ((Get-ReleaseSha256Hex $archivePath) -ne $oldSha) {
                    throw "归档既有 GitHub Release 资产失败：归档文件 SHA-256 不一致。"
                }
                $record['replacedPrevious'] = [ordered]@{ sha256 = $oldSha; bytes = [int64]$oldBytes.Length; archivedPath = $archivePath }
                $phase = 'github-release'
            }
        }
        $storeDir = Join-Path (Join-Path $script:SimStateRoot 'github') $tag
        if (-not (Test-Path -LiteralPath $storeDir -PathType Container)) {
            New-Item -ItemType Directory -Path $storeDir -Force | Out-Null
        }
        $storeZip = Join-Path $storeDir $zipLeaf
        [IO.File]::WriteAllBytes($storeZip, $artifactRaw)
        if ((Get-ReleaseSha256Hex $storeZip) -ne $artifactSha) {
            throw 'GITHUB_ASSET_MISMATCH: 写入模拟 GitHub Release 的资产 SHA-256 与清单不一致。'
        }
        $storeManifest = Join-Path $storeDir $manifestLeaf
        [IO.File]::WriteAllBytes($storeManifest, $manifestRaw)
        if ((Get-ReleaseSha256Hex $storeManifest) -ne $manifestSha) {
            throw 'GITHUB_ASSET_MISMATCH: 写入模拟 GitHub Release 的清单 SHA-256 不一致。'
        }
        $assets[$zipLeaf] = [ordered]@{
            version = $Version
            sha256 = $artifactSha; bytes = $artifactBytes; storePath = $storeZip
            manifestSha256 = $manifestSha; promotedAtUtc = $approvedAtUtc
        }
        $assets[$manifestLeaf] = [ordered]@{
            sha256 = $manifestSha; bytes = $manifestBytes; storePath = $storeManifest
            promotedAtUtc = $approvedAtUtc
        }
        Save-SimState
        $latestRow = @($script:SimState['items'] | Where-Object { $_['isLatest'] -eq $true }) | Select-Object -First 1
        $record['previousLatest'] = if ($null -ne $latestRow) { [string]$latestRow['version'] } else { $null }
        $record['latestAfter'] = $record['previousLatest']
        $record['latestChanged'] = $false
        $record['result'] = if ($idempotent) { 'idempotent' } elseif ($null -ne $existingAsset) { 'replaced' } else { 'published' }
        $record['idempotent'] = $idempotent
        $record['phase'] = 'done'
        try {
            Add-PublishLedgerRecord -Path $LedgerPath -Record $record
        } catch {
            Write-Warning "发布记录追加失败（渠道已记录）：$($_.Exception.Message)"
        }
        Write-Host ("完成：{0} 已晋升到 channel=github-release（模拟）tag={1}  SHA-256={2}" -f $Version, $tag, $artifactSha)
        exit 0
    }

    # ---- website channel ----
    if (!$Simulate) { Assert-ReleaseCheckout $root $manifest }
    $phase = 'auth'
    if ($Simulate) {
        Invoke-Api -Path '/api/auth/login' -Method POST -Json @{ identifier = $Identifier; password = 'sim' } | Out-Null
        Write-Host '模拟模式（本地 staging）：跳过真实管理员登录与网络请求。'
    } else {
        if ([string]::IsNullOrWhiteSpace($Password)) {
            throw '缺少管理员密码：请设置环境变量 UNCAD_ADMIN_PASSWORD，或用 -Password 传入。'
        }
        Write-Host '1/6 登录管理员…'
        Invoke-Api -Path '/api/auth/login' -Method POST `
            -Json @{ identifier = $Identifier; password = $Password } | Out-Null
        Write-Host '    登录成功'
    }

    $phase = 'list-releases'
    $rows = @(Get-AllReleaseRows)
    $existing = @($rows | Where-Object { [string]$_['version'] -eq $Version }) | Select-Object -First 1
    $previousLatestRow = @($rows | Where-Object { $_['isLatest'] -eq $true }) | Select-Object -First 1
    $previousLatestVersion = if ($null -ne $previousLatestRow) { [string]$previousLatestRow['version'] } else { $null }
    $record['previousLatest'] = $previousLatestVersion
    $record['latestAfter'] = $previousLatestVersion

    # ---- same-version guard: identical hash is idempotent, different/unknown needs override ----
    $phase = 'same-version-guard'
    $existingSha = $null
    $existingBytes = $null
    $existingDiffers = $false
    $idempotent = $false
    if ($null -ne $existing) {
        if ($null -ne $existing['sha256'] -and -not [string]::IsNullOrWhiteSpace([string]$existing['sha256'])) {
            $existingSha = ([string]$existing['sha256']).ToLowerInvariant()
        }
        if ($null -ne $existing['sizeBytes']) { $existingBytes = [int64]$existing['sizeBytes'] }
        if ([string]::IsNullOrWhiteSpace($existingSha)) {
            try {
                $existingRaw = Get-ReleaseArtifactBytes -TargetVersion $Version
                $existingSha = Get-ReleaseBytesSha256Hex -Bytes $existingRaw
                if ($null -eq $existingBytes) { $existingBytes = [int64]$existingRaw.Length }
            } catch {
                $existingSha = $null
            }
        }
        if ($null -ne $existingSha -and $existingSha -eq $artifactSha -and
            ($null -eq $existingBytes -or $existingBytes -eq $artifactBytes)) {
            $idempotent = $true
        } else {
            $existingDiffers = $true
        }
    }
    if ($existingDiffers -and -not $AllowReplaceExisting) {
        $shownExisting = if ([string]::IsNullOrWhiteSpace($existingSha)) { 'unknown' } else { $existingSha }
        throw ("SAME_VERSION_CONFLICT: 服务端已有 {0} 且产物不同/未知（existing sha={1}, manifest sha={2}）。拒绝静默覆盖；请只重发相同哈希，或带 -AllowReplaceExisting 并记录显式审批理由。" -f $Version, $shownExisting, $artifactSha)
    }
    if ($existingDiffers -and $AllowReplaceExisting) {
        $phase = 'archive-existing'
        if ([string]::IsNullOrWhiteSpace($existingSha)) {
            throw "无法归档既有 $Version 产物：服务端未记录可核实的 SHA-256，拒绝 -AllowReplaceExisting 以保留历史。"
        }
        try {
            $oldRaw = Get-ReleaseArtifactBytes -TargetVersion $Version
        } catch {
            throw "无法下载既有 $Version 产物用于历史归档：$($_.Exception.Message)。拒绝 -AllowReplaceExisting。"
        }
        $oldSha = Get-ReleaseBytesSha256Hex -Bytes $oldRaw
        if ($oldSha -ne $existingSha) {
            throw "既有 $Version 产物下载后的 SHA-256 '$oldSha' 与记录 '$existingSha' 不一致，拒绝覆盖。"
        }
        $archiveDir = Join-Path (Join-Path $HistoryRoot $Version) $oldSha
        if (-not (Test-Path -LiteralPath $archiveDir -PathType Container)) {
            New-Item -ItemType Directory -Path $archiveDir -Force | Out-Null
        }
        $archivePath = Join-Path $archiveDir $zipLeaf
        [IO.File]::WriteAllBytes($archivePath, $oldRaw)
        if ((Get-ReleaseSha256Hex $archivePath) -ne $oldSha) {
            throw "归档既有 $Version 产物失败：归档文件 SHA-256 不一致。"
        }
        $record['replacedPrevious'] = [ordered]@{
            sha256 = $oldSha; bytes = [int64]$oldRaw.Length; archivedPath = $archivePath
        }
        Write-Host ("    已归档既有产物：{0}（SHA-256={1}）" -f $archivePath, $oldSha)
    }

    # ---- upload ----
    $phase = 'upload'
    Write-Host ("2/6 上传安装包（PUT /api/admin/releases/{0}/package）…" -f $Version)
    $upload = Invoke-Api -Path "/api/admin/releases/$Version/package" -Method PUT `
        -Raw $artifactRaw -ContentType 'application/zip'
    $info = $upload.Data
    if ($null -eq $info -or ([string]$info.sha256).ToLowerInvariant() -ne $artifactSha) {
        throw "ARTIFACT_SHA_MISMATCH: 服务端记录的 SHA-256 '$($info.sha256)' 与已验证产物 '$artifactSha' 不一致。"
    }
    if ([int64]$info.sizeBytes -ne $artifactBytes) {
        throw "ARTIFACT_SIZE_MISMATCH: 服务端记录的字节数 $($info.sizeBytes) 与已验证产物 $artifactBytes 不一致。"
    }
    Write-Host ("    已上传：{0} 字节  SHA-256={1}  created={2}" -f $info.sizeBytes, $info.sha256, $info.created)

    # Find the server row for this version (upload creates it when missing).
    $phase = 'enable'
    $rows = @(Get-AllReleaseRows)
    $row = @($rows | Where-Object { [string]$_['version'] -eq $Version }) | Select-Object -First 1
    if ($null -eq $row) { throw "服务端版本列表里找不到 $Version（安装包上传应已自动创建）。" }
    $enableUpdate = [ordered]@{ version = $Version; isEnabled = $true }
    if ($null -ne $notes) { $enableUpdate['notes'] = $notes }
    $enabled = (Invoke-Api -Path "/api/admin/releases/$($row['id'])" -Method PUT -Json $enableUpdate).Data
    if ($null -eq $enabled -or $null -eq $enabled.item -or $enabled.item.isEnabled -ne $true) {
        throw "服务端未能启用版本记录 $Version（isEnabled 未确认）。"
    }
    Write-Host ("3/6 版本记录已启用：isEnabled={0} isLatest={1}" -f $enabled.item.isEnabled, $enabled.item.isLatest)

    # ---- verify the public download BEFORE touching latest ----
    $phase = 'download-verify'
    Write-Host '4/6 校验公开下载链路（切换 latest 之前）…'
    $downloaded = Get-ReleaseArtifactBytes -TargetVersion $Version
    $downloadedSha = Get-ReleaseBytesSha256Hex -Bytes $downloaded
    if ([int64]$downloaded.Length -ne $artifactBytes -or $downloadedSha -ne $artifactSha) {
        throw "DOWNLOAD_MISMATCH: 公开下载内容与已验证产物不一致：{0} 字节 sha={1}（期望 {2} 字节 sha={3}）。" -f $downloaded.Length, $downloadedSha, $artifactBytes, $artifactSha
    }
    Write-Host ("    未登录下载成功：{0} 字节  SHA-256 一致" -f $downloaded.Length)

    if ($NoLatest) {
        $phase = 'done'
        $latestResponse = Invoke-Api -Path '/api/releases/latest'
        $latestAfter = [string]$latestResponse.Data.version
        $record['latestAfter'] = $latestAfter
        $record['latestChanged'] = ($latestAfter -ne $previousLatestVersion)
        if ($record['latestChanged']) {
            Write-Warning ("-NoLatest 指定不切换最新版本，但公开 latest 从 '{0}' 变成了 '{1}'（可能是旧 latest 缺失安装包后的服务端回退）；请人工核对。" -f $previousLatestVersion, $latestAfter)
        }
        $record['result'] = if ($idempotent) { 'idempotent' } else { 'published' }
        $record['idempotent'] = $idempotent
        try {
            Add-PublishLedgerRecord -Path $LedgerPath -Record $record
        } catch {
            Write-Warning "发布记录追加失败（渠道已发布）：$($_.Exception.Message)"
        }
        Write-Host ("完成：{0} 已上传（-NoLatest，未切换最新版本；当前 latest={1}）。" -f $Version, $latestAfter)
        exit 0
    }

    # ---- switch latest, verify, and roll back on failure ----
    $phase = 'latest-switch'
    Write-Host '5/6 切换最新版本…'
    $latestUpdate = [ordered]@{ version = $Version; isEnabled = $true; isLatest = $true }
    if ($null -ne $notes) { $latestUpdate['notes'] = $notes }
    $updated = (Invoke-Api -Path "/api/admin/releases/$($row['id'])" -Method PUT -Json $latestUpdate).Data
    if ($null -eq $updated -or $null -eq $updated.item -or $updated.item.isLatest -ne $true) {
        throw "服务端未能将 $Version 标记为 isLatest。"
    }
    Write-Host ("    版本记录已更新：isLatest={0} isEnabled={1} 降级旧版本={2}" -f `
            $updated.item.isLatest, $updated.item.isEnabled, $updated.demoted)

    $phase = 'latest-verify'
    Write-Host '6/6 校验公开最新版本…'
    $rollbackSucceeded = $false
    try {
        # /api/releases/latest 返回扁平对象（version/notes/sha256/downloadUrl），
        # 不像管理端接口那样包在 item 里。
        $latest = (Invoke-Api -Path '/api/releases/latest').Data
        if ([string]$latest.version -ne $Version) {
            throw "公开的最新版本不是 $Version，而是 $($latest.version)"
        }
        if (([string]$latest.sha256).ToLowerInvariant() -ne $artifactSha) {
            throw "公开的最新版本 SHA-256 不一致：$($latest.sha256)"
        }
    } catch {
        $latestError = $_.Exception.Message
        Write-Warning ("最新版本回读校验失败：{0}；尝试回滚到上一个 latest '{1}'…" -f $latestError, $previousLatestVersion)
        try {
            if ($null -ne $previousLatestVersion -and $previousLatestVersion -ne $Version) {
                $previousRow = @($rows | Where-Object { [string]$_['version'] -eq $previousLatestVersion }) | Select-Object -First 1
                if ($null -eq $previousRow) {
                    throw "找不到上一个 latest 版本 $previousLatestVersion 的记录，无法回滚。"
                }
                $rollbackUpdate = [ordered]@{ version = $previousLatestVersion; isEnabled = $true; isLatest = $true }
                Invoke-Api -Path "/api/admin/releases/$($previousRow['id'])" -Method PUT -Json $rollbackUpdate | Out-Null
                $afterRollback = (Invoke-Api -Path '/api/releases/latest').Data
                if ([string]$afterRollback.version -ne $previousLatestVersion) {
                    throw "回滚后公开 latest 是 '$($afterRollback.version)'，不是 '$previousLatestVersion'。"
                }
                $rollbackSucceeded = $true
                $record['latestAfter'] = $previousLatestVersion
                $record['latestChanged'] = $false
                Write-Host ("ROLLBACK_OK: public latest restored to '{0}'." -f $record['latestAfter'])
            } elseif ($null -ne $previousLatestVersion -and $previousLatestVersion -eq $Version) {
                # This version was already latest before the republish; nothing to demote.
                $rollbackSucceeded = $false
                throw "该版本此前已是 latest，无法恢复旧内容；latest 仍指向 $Version。"
            } else {
                # No latest existed before this publish: undo our promotion/enable.
                $undoUpdate = [ordered]@{ version = $Version; isEnabled = $false; isLatest = $false }
                Invoke-Api -Path "/api/admin/releases/$($row['id'])" -Method PUT -Json $undoUpdate | Out-Null
                $afterUndo = $null
                try { $afterUndo = (Invoke-Api -Path '/api/releases/latest').Data } catch { $afterUndo = $null }
                if ($null -ne $afterUndo -and [string]$afterUndo.version -eq $Version) {
                    throw "撤销 $Version 后公开 latest 仍指向它。"
                }
                $rollbackSucceeded = $true
                $record['latestAfter'] = if ($null -ne $afterUndo) { [string]$afterUndo.version } else { $null }
                $record['latestChanged'] = $false
                Write-Host ("ROLLBACK_OK: public latest restored to '{0}'." -f $record['latestAfter'])
            }
            Write-Warning ("回滚成功：公开 latest 已恢复为 '{0}'。" -f $record['latestAfter'])
        } catch {
            $rollbackError = $_.Exception.Message
            Write-Warning ("回滚失败：{0}。请立即人工核对 /api/releases/latest 并修复。" -f $rollbackError)
            throw ("LATEST_VERIFY_FAILED: {0}；回滚失败：{1}；latest 当前可能指向 {2}。" -f $latestError, $rollbackError, $Version)
        }
        throw ("LATEST_VERIFY_FAILED: {0}；已回滚到上一个 latest '{1}'。" -f $latestError, $previousLatestVersion)
    }

    # ---- success record ----
    $phase = 'done'
    $record['latestAfter'] = $Version
    $record['latestChanged'] = ($previousLatestVersion -ne $Version -or $updated.demoted -gt 0)
    $record['result'] = if ($idempotent) { 'idempotent' } elseif ($record['replacedPrevious']) { 'replaced' } else { 'published' }
    $record['idempotent'] = $idempotent
    try {
        Add-PublishLedgerRecord -Path $LedgerPath -Record $record
    } catch {
        Write-Warning "发布记录追加失败（渠道已发布）：$($_.Exception.Message)"
    }
    $downloadUrl = $script:BaseUrl + '/api/releases/' + $Version + '/download'
    Write-Host ''
    Write-Host ("完成：{0} 已托管在 {1}" -f $Version, $downloadUrl)
    Write-Host ("  产物 SHA-256={0}  源 commit={1}  审批={2} ({3})" -f $artifactSha, $ExpectedCommit, $ApprovedBy, $ApprovalRef)
    exit 0
}
catch {
    $message = $_.Exception.Message
    $rejectedPhases = @('preflight', 'same-version-guard', 'archive-existing')
    if ($rejectedPhases -contains $phase) {
        $record['result'] = 'rejected'
    } else {
        $record['result'] = 'failed'
    }
    $record['phase'] = $phase
    $record['error'] = $message
    try {
        Add-PublishLedgerRecord -Path $LedgerPath -Record $record
    } catch {
        Write-Warning "失败记录追加失败：$($_.Exception.Message)"
    }
    throw
}
