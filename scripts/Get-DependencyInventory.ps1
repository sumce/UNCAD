# =====================================================================
# scripts/Get-DependencyInventory.ps1 —— UNCAD 依赖清单 / SBOM / 漏洞扫描
#
# 用途(#22):
#   从已还原的 project.assets.json 生成"解析后"依赖清单(直接/传递、许可、
#   SHA-512、原生负载)与 CycloneDX 1.5 SBOM,并核对 vendored three.js 与
#   LA BatchPlot 的来源、pdfium/WebView2 原生负载的 x64 架构。
#   可选的 NuGet 漏洞扫描(--VulnerabilityScan)走当前 NuGet 源;结果原样记录,
#   扫描失败/未执行都如实写入,不把"未扫描"当成"无漏洞"。
#
# 用法:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Get-DependencyInventory.ps1
#   .\scripts\Get-DependencyInventory.ps1 -NoRestore -VulnerabilityScan
#   .\scripts\Get-DependencyInventory.ps1 -Profile Local -NoRestore
#
# 参数:
#   -Profile Hosted|Local  Hosted = Autodesk NuGet 引用程序集(CI/发布);
#                          Local  = 本机真实 AutoCAD DLL(默认还原图)。
#                          两个档位的锁文件不同,见 Directory.Build.props。
#   -NoRestore             不先跑锁文件还原(CI 已还原时用)。
#   -VulnerabilityScan     额外执行 dotnet list package --vulnerable;
#                          结果写入 vulnerable-packages.json,网络失败不阻断
#                          清单生成,但会在输出中标记 success=false。
#   -OutputDirectory       默认 artifacts\dependencies(已被 .gitignore 忽略)。
#
# 输出:
#   dependency-inventory.json  机器可读清单(含扫描状态与限制说明)
#   sbom.cdx.json              CycloneDX 1.5 SBOM
#   dependency-inventory.md    人读摘要
#   vulnerable-packages.json   仅 -VulnerabilityScan 时生成,为 NuGet 原始输出
#
# 退出码:
#   0 = 清单/SBOM 生成成功(漏洞扫描失败只记录,不改变退出码)
#   1 = 还原、依赖清单或原生/来源校验失败
# =====================================================================
[CmdletBinding()]
param(
    [ValidateSet("Hosted", "Local")]
    [string]$Profile = "Hosted",
    [switch]$NoRestore,
    [switch]$VulnerabilityScan,
    [string]$OutputDirectory = "artifacts\dependencies"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Write-Step([string]$message) { Write-Host ("[deps] " + $message) -ForegroundColor Cyan }
function Fail([string]$message) { throw $message }
function ConvertTo-Utf8NoBomFile([string]$path, [string]$text) {
    $parent = Split-Path -Parent $path
    if ($parent -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    [IO.File]::WriteAllText($path, $text, $utf8)
}
function Get-LfSha256([string]$path) {
    $text = ([IO.File]::ReadAllText($path)) -replace "`r`n", "`n"
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))
        return ([BitConverter]::ToString($bytes) -replace "-", "").ToLowerInvariant()
    } finally { $sha.Dispose() }
}
function Get-FileSha256([string]$path) {
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Get-PeInfo([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 0x100 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { return $null }
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($pe -le 0 -or $pe + 24 -ge $bytes.Length) { return $null }
    if ($bytes[$pe] -ne 0x50 -or $bytes[$pe + 1] -ne 0x45) { return $null }
    $machine = [BitConverter]::ToUInt16($bytes, $pe + 4)
    $characteristics = [BitConverter]::ToUInt16($bytes, $pe + 22)
    $arch = switch ($machine) {
        0x8664 { "x64" }
        0x14C { "x86" }
        0xAA64 { "arm64" }
        default { "0x{0:X4}" -f $machine }
    }
    return [pscustomobject]@{
        Machine = $arch
        IsDll = (($characteristics -band 0x2000) -ne 0)
        Bytes = $bytes.Length
    }
}

function Read-PackageMetadata([string]$packageFolder) {
    $meta = [ordered]@{
        license = ""
        licenseType = ""
        licenseSource = ""
        licensePath = ""
        authors = ""
        projectUrl = ""
        repositoryUrl = ""
        repositoryCommit = ""
    }
    if (-not $packageFolder -or -not (Test-Path -LiteralPath $packageFolder -PathType Container)) {
        return $meta
    }
    $nuspec = Get-ChildItem -LiteralPath $packageFolder -Filter *.nuspec -File -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (-not $nuspec) { return $meta }
    try {
        [xml]$doc = Get-Content -LiteralPath $nuspec.FullName -Raw
        $node = $doc.package.metadata
        if ($null -eq $node) { return $meta }
        if ($node.authors) { $meta.authors = ([string]$node.authors).Trim() }
        if ($node.projectUrl) { $meta.projectUrl = ([string]$node.projectUrl).Trim() }
        if ($node.repository) {
            if ($node.repository.url) { $meta.repositoryUrl = [string]$node.repository.url }
            if ($node.repository.commit) { $meta.repositoryCommit = [string]$node.repository.commit }
        }
        if ($node.license) {
            $licenseType = [string]$node.license.type
            $licenseValue = ([string]$node.license.InnerText).Trim()
            if ($licenseType -eq "expression" -and $licenseValue) {
                $meta.license = $licenseValue
                $meta.licenseType = "expression"
                $meta.licenseSource = "nuspec"
            } elseif ($licenseType -eq "file" -and $licenseValue) {
                $licenseFile = Join-Path $packageFolder $licenseValue
                if (Test-Path -LiteralPath $licenseFile -PathType Leaf) {
                    $meta.license = "file:" + $licenseValue
                    $meta.licenseType = "file"
                    $meta.licenseSource = "nuspec"
                    $meta.licensePath = $licenseFile
                } else {
                    $meta.license = "file:" + $licenseValue + " (missing in package)"
                    $meta.licenseType = "file"
                    $meta.licenseSource = "nuspec"
                }
            }
        }
        if (-not $meta.license -and $node.licenseUrl) {
            $meta.license = ([string]$node.licenseUrl).Trim()
            $meta.licenseType = "url"
            $meta.licenseSource = "nuspec licenseUrl"
        }
    } catch {
        $meta.license = ""
        $meta.licenseSource = "unreadable nuspec: " + $_.Exception.Message
    }
    return $meta
}

$productVersion = ""
$versionPropsPath = Join-Path $root "src\UNCAD.Version.props"
if (Test-Path -LiteralPath $versionPropsPath -PathType Leaf) {
    try {
        [xml]$versionProps = Get-Content -LiteralPath $versionPropsPath -Raw
        $productVersion = [string]$versionProps.Project.PropertyGroup.Version
        $productFileVersion = [string]$versionProps.Project.PropertyGroup.AssemblyVersion
    } catch { }
}
if (-not $productVersion) { $productVersion = "unknown" }
if (-not $productFileVersion) { $productFileVersion = "" }

$sdkVersion = ""
try { $sdkVersion = (& dotnet --version 2>$null | Select-Object -First 1) } catch { }
$commit = ""
try {
    $gitOut = & git -C $root rev-parse HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $gitOut) { $commit = ([string]($gitOut | Select-Object -First 1)).Trim() }
} catch { }

$slnx = Join-Path $root "UNCAD.slnx"
if (-not (Test-Path -LiteralPath $slnx -PathType Leaf)) { Fail "Missing solution: $slnx" }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Fail "dotnet is not on PATH." }
$outputPath = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $root $OutputDirectory }
New-Item -ItemType Directory -Force -Path $outputPath | Out-Null

# ---------- 1. restore (locked mode) ----------
if (-not $NoRestore) {
    $restoreArgs = @("restore", $slnx, "--locked-mode", "-p:UseAutoCadNuGet=$($Profile -eq 'Hosted')")
    Write-Step ("dotnet " + ($restoreArgs -join " "))
    & dotnet @restoreArgs
    if ($LASTEXITCODE -ne 0) { Fail "Locked restore failed (exit $LASTEXITCODE)." }
}

# ---------- 2. inventory from project.assets.json ----------
$slnText = [IO.File]::ReadAllText($slnx)
$projectPaths = @([regex]::Matches($slnText, '<Project\s+Path="([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
if ($projectPaths.Count -le 0) { Fail "No projects found in $slnx" }

$packages = @{}
$projects = New-Object System.Collections.Generic.List[object]
$lockFiles = New-Object System.Collections.Generic.List[object]

foreach ($relativeProject in $projectPaths) {
    $projectFile = Join-Path $root ($relativeProject -replace "/", "\")
    $projectDir = Split-Path -Parent $projectFile
    $assetsPath = Join-Path $projectDir "obj\project.assets.json"
    if (-not (Test-Path -LiteralPath $assetsPath -PathType Leaf)) {
        Fail "Missing restore assets: $assetsPath (run a restore first)."
    }
    $assets = Get-Content -LiteralPath $assetsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $projectName = [string]$assets.project.restore.projectName
    if (-not $projectName) { $projectName = [IO.Path]::GetFileNameWithoutExtension($projectFile) }
    $projectRelative = $relativeProject -replace "\\", "/"

    # Both profiles write obj/project.assets.json. Reject stale assets before
    # labelling the inventory or running a scan against the wrong graph.
    $hostedProject = $Profile -eq "Hosted" -and $projectName -ne "PianNoCN"
    $hasAutodesk = @($assets.libraries.PSObject.Properties.Name -like "AutoCAD.NET/*").Count -gt 0
    if ($hostedProject -ne $hasAutodesk) {
        Fail "Restore profile mismatch for $projectRelative. Restore the $Profile profile first."
    }
    $lockName = if ($hostedProject) { "packages.hosted.lock.json" } else { "packages.lock.json" }
    $lockPath = Join-Path $projectDir $lockName
    $lock = Get-Content -LiteralPath $lockPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $lockedPackages = @{}
    foreach ($framework in $lock.dependencies.PSObject.Properties) {
        foreach ($entry in $framework.Value.PSObject.Properties) {
            if ($entry.Value.type -eq "Project") { continue }
            $lockedPackages["$($entry.Name)/$($entry.Value.resolved)"] = $entry.Value.contentHash
        }
    }
    foreach ($entry in $assets.libraries.PSObject.Properties) {
        if ($entry.Value.type -ne "package") { continue }
        if (-not $entry.Value.sha512 -or $lockedPackages[$entry.Name] -cne $entry.Value.sha512) {
            Fail "Resolved package $($entry.Name) does not match $lockPath. Run locked restore."
        }
        $lockedPackages.Remove($entry.Name)
    }
    if ($lockedPackages.Count -gt 0) { Fail "Incomplete restore assets for $lockPath. Run locked restore." }
    $lockFiles.Add([pscustomobject]@{
        path = ((Split-Path -Parent $projectRelative) -replace "\\", "/") + "/" + $lockName
        sha256 = (Get-FileSha256 $lockPath)
    })

    $directByFramework = @{}
    $frameworkNames = @()
    foreach ($fwProperty in $assets.project.frameworks.PSObject.Properties) {
        $frameworkNames += [string]$fwProperty.Name
        $directSet = @{}
        if ($fwProperty.Value.dependencies) {
            foreach ($dep in $fwProperty.Value.dependencies.PSObject.Properties) {
                $directSet[[string]$dep.Name] = $true
            }
        }
        $directByFramework[[string]$fwProperty.Name] = $directSet
    }

    $targetNames = @()
    if ($assets.targets) {
        foreach ($targetProperty in $assets.targets.PSObject.Properties) {
            $targetNames += [string]$targetProperty.Name
            $fwName = [string]$targetProperty.Name
            $directSet = if ($directByFramework.ContainsKey($fwName)) { $directByFramework[$fwName] } else { @{} }
            foreach ($packageProperty in $targetProperty.Value.PSObject.Properties) {
                $key = [string]$packageProperty.Name
                $slash = $key.LastIndexOf("/")
                if ($slash -le 0) { continue }
                $name = $key.Substring(0, $slash)
                $version = $key.Substring($slash + 1)
                $library = $assets.libraries.PSObject.Properties[$key].Value
                if ($null -eq $library -or [string]$library.type -ne "package") { continue }
                $targetEntry = $packageProperty.Value
                $id = $name + "@" + $version

                if (-not $packages.ContainsKey($id)) {
                    $packages[$id] = @{
                        name = $name
                        version = $version
                        directIn = @{}
                        usedBy = @{}
                        frameworks = @{}
                        dependencies = @{}
                        nativeAssets = New-Object System.Collections.Generic.List[object]
                        libraryPath = [string]$library.path
                        sha512 = [string]$library.sha512
                    }
                }
                $record = $packages[$id]
                $record.usedBy[$projectName] = $true
                if ($directSet.ContainsKey($name)) { $record.directIn[$projectName] = $true }
                $record.frameworks[$fwName] = $true
                if ($targetEntry.dependencies) {
                    foreach ($dependency in $targetEntry.dependencies.PSObject.Properties) {
                        $record.dependencies[[string]$dependency.Name] = [string]$dependency.Value
                    }
                }
                if ($targetEntry.runtimeTargets) {
                    foreach ($runtimeTarget in $targetEntry.runtimeTargets.PSObject.Properties) {
                        if ([string]$runtimeTarget.Value.assetType -ne "native") { continue }
                        $nativePath = [string]$runtimeTarget.Name
                        $rid = [string]$runtimeTarget.Value.rid
                        $existing = $record.nativeAssets | Where-Object { $_.path -eq $nativePath -and $_.rid -eq $rid }
                        if (-not $existing) {
                            $record.nativeAssets.Add([pscustomobject]@{ path = $nativePath; rid = $rid; from = "runtimeTargets" })
                        }
                    }
                }
                if ($targetEntry.native) {
                    foreach ($native in $targetEntry.native.PSObject.Properties) {
                        $nativePath = [string]$native.Name
                        $existing = $record.nativeAssets | Where-Object { $_.path -eq $nativePath }
                        if (-not $existing) {
                            $record.nativeAssets.Add([pscustomobject]@{ path = $nativePath; rid = "any"; from = "native" })
                        }
                    }
                }
            }
        }
    }

    $directNames = New-Object System.Collections.Generic.List[string]
    foreach ($fw in $directByFramework.Keys) {
        foreach ($name in $directByFramework[$fw].Keys) { $directNames.Add([string]$name) }
    }
    $projects.Add([pscustomobject]@{
        name = $projectName
        path = $projectRelative
        frameworks = @($frameworkNames | Sort-Object -Unique)
        targets = @($targetNames | Sort-Object -Unique)
        directPackages = @($directNames | Sort-Object -Unique)
    })
}

# ---------- 3. package folders, licences, native payloads ----------
$packageFolders = @()
foreach ($assetsProject in $projects) {
    $assetsPath = Join-Path $root (($assetsProject.path) -replace "/", "\")
    $assetsFile = Join-Path (Split-Path -Parent $assetsPath) "obj\project.assets.json"
    $assets = Get-Content -LiteralPath $assetsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($assets.packageFolders) {
        foreach ($folder in $assets.packageFolders.PSObject.Properties) {
            if ($packageFolders -notcontains [string]$folder.Name) { $packageFolders += [string]$folder.Name }
        }
    }
}

$nativePayloads = New-Object System.Collections.Generic.List[object]
$packageInventory = New-Object System.Collections.Generic.List[object]

foreach ($id in ($packages.Keys | Sort-Object)) {
    $record = $packages[$id]
    $packageFolder = $null
    foreach ($folder in $packageFolders) {
        $candidate = Join-Path $folder $record.libraryPath
        if (Test-Path -LiteralPath $candidate -PathType Container) { $packageFolder = $candidate; break }
    }
    $meta = Read-PackageMetadata $packageFolder
    $sha512Hex = ""
    if ($record.sha512) {
        try { $sha512Hex = ([BitConverter]::ToString([Convert]::FromBase64String($record.sha512)) -replace "-", "").ToLowerInvariant() } catch { }
    }
    $nativeRecords = New-Object System.Collections.Generic.List[object]
    foreach ($native in $record.nativeAssets) {
        $nativeFile = if ($packageFolder) { Join-Path $packageFolder ($native.path -replace "/", "\") } else { "" }
        $exists = ($nativeFile -and (Test-Path -LiteralPath $nativeFile -PathType Leaf))
        $pe = if ($exists) { Get-PeInfo $nativeFile } else { $null }
        $entry = [pscustomobject]@{
            package = $record.name + "@" + $record.version
            path = $native.path
            rid = $native.rid
            presentInPackage = [bool]$exists
            sha256 = if ($exists) { Get-FileSha256 $nativeFile } else { "" }
            bytes = if ($exists) { (Get-Item -LiteralPath $nativeFile).Length } else { 0 }
            peMachine = if ($pe) { $pe.Machine } else { "" }
            isDll = if ($pe) { $pe.IsDll } else { $false }
        }
        $nativeRecords.Add($entry)
        if ($exists -and $native.rid -eq "win-x64" -and $native.path.EndsWith(".dll", [StringComparison]::OrdinalIgnoreCase)) {
            $nativePayloads.Add($entry)
        }
    }

    $packageInventory.Add([pscustomobject]@{
        name = $record.name
        version = $record.version
        direct = ($record.directIn.Count -gt 0)
        directIn = @($record.directIn.Keys | Sort-Object)
        usedBy = @($record.usedBy.Keys | Sort-Object)
        frameworks = @($record.frameworks.Keys | Sort-Object)
        dependencies = $record.dependencies
        purl = "pkg:nuget/" + $record.name + "@" + $record.version
        sha512 = $sha512Hex
        license = $meta.license
        licenseType = $meta.licenseType
        licenseSource = $meta.licenseSource
        authors = $meta.authors
        projectUrl = $meta.projectUrl
        repositoryUrl = $meta.repositoryUrl
        repositoryCommit = $meta.repositoryCommit
        nativeAssets = @($nativeRecords | ForEach-Object { $_ })
    })

}

# Required native payloads: fail loudly rather than shipping a broken plugin.
$requiredNative = @(
    @{ package = "Docnet.Core"; path = "runtimes/win-x64/native/pdfium.dll"; label = "pdfium.dll" },
    @{ package = "Microsoft.Web.WebView2"; path = "runtimes/win-x64/native/WebView2Loader.dll"; label = "WebView2Loader.dll" }
)
foreach ($required in $requiredNative) {
    $found = @($packageInventory | Where-Object {
            ($_.name + "@" + $_.version) -like ($required.package + "@*")
        } | ForEach-Object { $_.nativeAssets } | Where-Object {
            $_.rid -eq "win-x64" -and $_.path -eq $required.path
        })
    if ($found.Count -eq 0) { Fail ("Required native payload not found in resolved assets: {0} / {1}" -f $required.package, $required.path) }
    $payload = $found[0]
    if (-not $payload.presentInPackage) { Fail ("Required native payload is missing from the package folder: {0}" -f $required.path) }
    if ($payload.peMachine -ne "x64" -or -not $payload.isDll) {
        Fail ("Required native payload is not an x64 DLL: {0} (machine={1})" -f $required.path, $payload.peMachine)
    }
}

# ---------- 4. three.js provenance ----------
$threeProvenancePath = Join-Path $root "docs\three-js-provenance.json"
if (-not (Test-Path -LiteralPath $threeProvenancePath -PathType Leaf)) { Fail "Missing three.js provenance: $threeProvenancePath" }
$threeProvenance = Get-Content -LiteralPath $threeProvenancePath -Raw -Encoding UTF8 | ConvertFrom-Json
$threeFiles = New-Object System.Collections.Generic.List[object]
foreach ($file in $threeProvenance.files) {
    $full = Join-Path $root ($file.path -replace "/", "\")
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { Fail "Missing vendored three.js file: $($file.path)" }
    $actual = Get-LfSha256 $full
    if ($actual -ne [string]$file.sha256LfNormalized) {
        Fail ("three.js provenance hash mismatch for {0}: recorded={1} actual={2}" -f $file.path, $file.sha256LfNormalized, $actual)
    }
    $threeFiles.Add([pscustomobject]@{
        path = $file.path
        sha256LfNormalized = $actual
        upstreamPath = $file.upstreamPath
        upstreamSha256LfNormalized = $file.upstreamSha256LfNormalized
        identicalToUpstream = [bool]$file.identicalToUpstream
        modification = [string]$file.modification
    })
}
$threeComponents = @(
    [pscustomobject]@{
        name = "three.js"
        version = [string]$threeProvenance.upstream.npmVersion
        purl = "pkg:npm/three@" + [string]$threeProvenance.upstream.npmVersion
        license = [string]$threeProvenance.license
        purpose = [string]$threeProvenance.purpose
        upstreamRepository = [string]$threeProvenance.upstream.repository
        upstreamTag = [string]$threeProvenance.upstream.tag
        upstreamCommit = [string]$threeProvenance.upstream.commit
        upgradePolicy = [string]$threeProvenance.upgradePolicy
        files = @($threeFiles | Where-Object { $_.path -notlike "*OrbitControls.js" })
    },
    [pscustomobject]@{
        name = "three.js OrbitControls"
        version = [string]$threeProvenance.upstream.npmVersion
        purl = "pkg:npm/three@" + [string]$threeProvenance.upstream.npmVersion + "#examples/jsm/controls/OrbitControls.js"
        license = [string]$threeProvenance.license
        purpose = "OrbitControls camera controls loaded by the U1U 3D preview page."
        upstreamRepository = [string]$threeProvenance.upstream.repository
        upstreamTag = [string]$threeProvenance.upstream.tag
        upstreamCommit = [string]$threeProvenance.upstream.commit
        upgradePolicy = [string]$threeProvenance.upgradePolicy
        files = @($threeFiles | Where-Object { $_.path -like "*OrbitControls.js" })
    }
)

# ---------- 5. web assets and vendored LA BatchPlot / PianNoCN ----------
$webRoot = Join-Path $root "src\UNCAD\Web\QuickLineOrbit"
$webAssets = New-Object System.Collections.Generic.List[object]
if (Test-Path -LiteralPath $webRoot -PathType Container) {
    foreach ($file in Get-ChildItem -LiteralPath $webRoot -Recurse -File | Sort-Object FullName) {
        $relative = $file.FullName.Substring($root.Length).TrimStart("\") -replace "\\", "/"
        $role = switch -Wildcard ($relative) {
            "*vendor/three/*" { "vendored three.js (see docs/three-js-provenance.json)" }
            "*/app.js" { "U1U 3D preview page logic" }
            "*/index.html" { "U1U 3D preview page shell" }
            "*/styles.css" { "U1U 3D preview page styles" }
            default { "web asset" }
        }
        $webAssets.Add([pscustomobject]@{
            path = $relative
            bytes = $file.Length
            sha256 = (Get-FileSha256 $file.FullName)
            role = $role
        })
    }
}

# Vite emits this header from the modules with rendered code. Reading the shipped
# file works for both restore profiles and requires no Node installation.
$webEntry = Join-Path $webRoot "app.js"
$header = @(Get-Content -LiteralPath $webEntry -TotalCount 2 -Encoding UTF8)
if ($header.Count -ne 2 -or $header[1] -notmatch '^UNCAD_WEB_COMPONENTS (\[.*\])$') {
    Fail "Missing Web 3D runtime inventory. Rebuild src/RouteWeb."
}
$webRuntime = @(ConvertFrom-Json -InputObject $Matches[1])
foreach ($dependency in $webRuntime) {
    if (!$dependency.name -or !$dependency.version -or !$dependency.license) {
        Fail "Incomplete Web 3D component record."
    }
}

$laReadmePath = Join-Path $root "vendor\la-batchplot\README.md"
$laLicensePath = Join-Path $root "vendor\la-batchplot\LICENSE"
if (-not (Test-Path -LiteralPath $laReadmePath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $laLicensePath -PathType Leaf)) {
    Fail "Missing vendor/la-batchplot README.md or LICENSE."
}
$laReadme = [IO.File]::ReadAllText($laReadmePath)
$laLicense = [IO.File]::ReadAllText($laLicensePath)
$laCommit = "225e699c3c2d8feb1099222b390938e7a50e2944"
if ($laReadme -notmatch [regex]::Escape($laCommit)) { Fail "vendor/la-batchplot/README.md does not record upstream commit $laCommit." }
if ($laReadme -notmatch "v1\.15\.14") { Fail "vendor/la-batchplot/README.md does not record upstream tag v1.15.14." }
if ($laLicense -notmatch "MIT License") { Fail "vendor/la-batchplot/LICENSE does not contain the MIT License text." }
$laVendored = [pscustomobject]@{
    name = "LA BatchPlot / PianNoCN"
    version = "1.15.14"
    purl = "pkg:github/Edwardhehe/batchPrintZWCAD@$laCommit"
    license = "MIT"
    licenseFile = "vendor/la-batchplot/LICENSE"
    licenseSha256 = (Get-FileSha256 $laLicensePath)
    upstreamRepository = "https://github.com/Edwardhehe/batchPrintZWCAD"
    upstreamTag = "v1.15.14"
    upstreamCommit = $laCommit
    purpose = "Vendored LA batch-print module (UNCAD.BatchPlot + PianNoCN) and PIA2/PIA3 plotter templates."
    upgradePolicy = "Upgrade from one upstream tag; keep vendor/la-batchplot/README.md and LICENSE in sync; verify plotter templates, the bundle payload allowlist and U1DWG/U1PDF behaviour in a dedicated dependency PR."
}

$platformDependencies = @(
    [pscustomobject]@{
        name = "winsqlite3.dll"
        provider = "Windows (SQLite)"
        license = "Windows OS component; SQLite is public domain"
        purpose = "Machine workbook snapshot cache (UNCAD.Core.Excel.WindowsSqlite); loaded from System32, not redistributed."
        redistribution = "not redistributed"
    },
    [pscustomobject]@{
        name = "Microsoft Edge WebView2 Runtime"
        provider = "Microsoft (Evergreen runtime)"
        license = "Microsoft software licence; installed/updated outside the package"
        purpose = "Hosts the login window and the U1U 3D preview page when available; WPF is the fallback renderer."
        redistribution = "not redistributed (WebView2Loader.dll is; see native payloads)"
    }
)

# ---------- 6. optional NuGet vulnerability scan ----------
$generatedUtc = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
$scan = [ordered]@{
    performed = $false
    success = $false
    reason = "not requested; pass -VulnerabilityScan"
    command = ""
    profile = $Profile
    exitCode = $null
    timestampUtc = ""
    sources = @()
    vulnerablePackageCount = 0
    vulnerablePackages = @()
    rawFile = ""
    error = ""
    note = "NuGet audit covers NuGet packages only (direct + transitive) against the configured sources. Native payloads, Web assets and vendored source are not covered by this scan."
}
if ($VulnerabilityScan) {
    $scan.performed = $true
    $scan.reason = ""
    $scan.timestampUtc = $generatedUtc
    $vulnArgs = @("list", $slnx, "package", "--vulnerable", "--include-transitive", "--format", "json", "--no-restore")
    $scan.command = "dotnet " + ($vulnArgs -join " ")
    $previousLanguage = $env:DOTNET_CLI_UI_LANGUAGE
    $previousProfile = $env:UseAutoCadNuGet
    $env:DOTNET_CLI_UI_LANGUAGE = "en"
    if ($Profile -eq "Hosted") { $env:UseAutoCadNuGet = "true" }
    else { Remove-Item Env:\UseAutoCadNuGet -ErrorAction SilentlyContinue }
    try {
        $rawOutput = (& dotnet @vulnArgs 2>&1 | Out-String)
        $scan.exitCode = $LASTEXITCODE
    } catch {
        $rawOutput = [string]$_.Exception.Message
        $scan.exitCode = -1
    } finally {
        if ($null -eq $previousLanguage) { Remove-Item Env:\DOTNET_CLI_UI_LANGUAGE -ErrorAction SilentlyContinue }
        else { $env:DOTNET_CLI_UI_LANGUAGE = $previousLanguage }
        if ($null -eq $previousProfile) { Remove-Item Env:\UseAutoCadNuGet -ErrorAction SilentlyContinue }
        else { $env:UseAutoCadNuGet = $previousProfile }
    }
    $rawPath = Join-Path $outputPath "vulnerable-packages.json"
    ConvertTo-Utf8NoBomFile $rawPath $rawOutput
    $scan.rawFile = [IO.Path]::GetFileName($rawPath)
    if ($scan.exitCode -ne 0) {
        $scan.success = $false
        $scan.error = "dotnet list package --vulnerable exited with $($scan.exitCode)."
    } else {
        try {
            $jsonStart = $rawOutput.IndexOf("{")
            if ($jsonStart -lt 0) { throw "No JSON object in scan output." }
            $scanJson = $rawOutput.Substring($jsonStart) | ConvertFrom-Json
            if (-not $scanJson.sources -or @($scanJson.projects).Count -ne $projects.Count) {
                throw "NuGet audit returned no sources or an incomplete project list."
            }
            if ($scanJson.problems -or $rawOutput -match 'NU190[05]') {
                throw "NuGet reported problems while querying advisories. See the raw output."
            }
            $scan.success = $true
            if ($scanJson.sources) { $scan.sources = @($scanJson.sources | ForEach-Object { [string]$_ }) }
            $foundVulnerabilities = New-Object System.Collections.Generic.List[object]
            function Find-VulnerablePackages($node) {
                if ($null -eq $node) { return }
                if ($node -is [string]) { return }
                if ($node -is [System.Array] -or ($node -is [System.Collections.IEnumerable] -and -not ($node -is [System.Management.Automation.PSCustomObject]))) {
                    foreach ($item in $node) { Find-VulnerablePackages $item }
                    return
                }
                if ($node -is [System.Management.Automation.PSCustomObject]) {
                    $properties = @($node.PSObject.Properties)
                    $names = @($properties | ForEach-Object { $_.Name })
                    if (($names -contains "id") -and ($names -contains "vulnerabilities") -and $node.vulnerabilities) {
                        foreach ($vulnerability in @($node.vulnerabilities)) {
                            $severity = ""
                            $advisoryUrl = ""
                            if ($vulnerability.PSObject.Properties["severity"]) { $severity = [string]$vulnerability.severity }
                            if ($vulnerability.PSObject.Properties["advisoryurl"]) { $advisoryUrl = [string]$vulnerability.advisoryurl }
                            elseif ($vulnerability.PSObject.Properties["advisoryUrl"]) { $advisoryUrl = [string]$vulnerability.advisoryUrl }
                            $resolvedVersion = ""
                            if ($node.PSObject.Properties["resolvedVersion"]) { $resolvedVersion = [string]$node.resolvedVersion }
                            $foundVulnerabilities.Add([pscustomobject]@{
                                id = [string]$node.id
                                resolvedVersion = $resolvedVersion
                                severity = $severity
                                advisoryUrl = $advisoryUrl
                            })
                        }
                    }
                    foreach ($property in $properties) { Find-VulnerablePackages $property.Value }
                }
            }
            Find-VulnerablePackages $scanJson
            $scan.vulnerablePackages = @($foundVulnerabilities | ForEach-Object { $_ })
            $scan.vulnerablePackageCount = @($foundVulnerabilities |
                ForEach-Object { $_.id + "@" + $_.resolvedVersion } | Sort-Object -Unique).Count
        } catch {
            $scan.success = $false
            $scan.error = $_.Exception.Message
        }
    }
}

# ---------- 7. write inventory JSON / CycloneDX SBOM / markdown ----------
$inventory = [ordered]@{
    schema = 1
    generator = "scripts/Get-DependencyInventory.ps1"
    generatedUtc = $generatedUtc
    profile = $Profile
    product = [ordered]@{
        name = "UNCAD"
        version = $productVersion
        fileVersion = $productFileVersion
        commit = $commit
        sdk = $sdkVersion
        targetFramework = "net48"
        autocadHost = "AutoCAD 2022"
    }
    lockFiles = @($lockFiles | ForEach-Object { $_ })
    projects = @($projects | ForEach-Object { $_ })
    packages = @($packageInventory | ForEach-Object { $_ })
    nativePayloads = @($nativePayloads | ForEach-Object { $_ })
    vendored = [ordered]@{
        threeJs = [ordered]@{
            provenanceFile = "docs/three-js-provenance.json"
            upstream = $threeProvenance.upstream
            components = @($threeComponents | ForEach-Object { $_ })
        }
        laBatchPlot = $laVendored
    }
    webRuntime = $webRuntime
    webAssets = @($webAssets | ForEach-Object { $_ })
    platformDependencies = @($platformDependencies | ForEach-Object { $_ })
    vulnerabilityScan = $scan
    limitations = @(
        "Resolved graph for the '$Profile' restore profile only; the other profile has its own lock file and graph.",
        "Licence values are read from each package's nuspec (expression/file/URL) and are not a legal review.",
        "Native payloads listed are those resolved for win-x64 in this graph; package-shipped other-RID natives are not shipped by the bundle.",
        "The optional NuGet vulnerability scan covers NuGet packages only; native payloads, Web assets, vendored source (three.js, LA BatchPlot) and AutoCAD runtime are not audited by it.",
        "Bundle payload membership is enforced by build.ps1/release.ps1 and the bundle tests, not by this inventory."
    )
}

$inventoryJson = $inventory | ConvertTo-Json -Depth 12
ConvertTo-Utf8NoBomFile (Join-Path $outputPath "dependency-inventory.json") $inventoryJson

# CycloneDX 1.5 SBOM
$sbomComponents = New-Object System.Collections.Generic.List[object]
foreach ($package in $packageInventory) {
    $component = [ordered]@{
        "bom-ref" = "nuget:" + $package.name + "@" + $package.version
        type = "library"
        name = $package.name
        version = $package.version
        purl = $package.purl
        properties = @(
            [ordered]@{ name = "dependency:direct"; value = if ($package.direct) { "true" } else { "false" } },
            [ordered]@{ name = "used-by"; value = ($package.usedBy -join ",") },
            [ordered]@{ name = "license-source"; value = if ($package.licenseSource) { $package.licenseSource } else { "unknown" } }
        )
    }
    if ($package.sha512) {
        $component["hashes"] = @([ordered]@{ alg = "SHA-512"; content = $package.sha512 })
    }
    if ($package.license) {
        if ($package.licenseType -eq "expression" -and $package.license -match '^[A-Za-z0-9.+\-]+$') {
            $component["licenses"] = @([ordered]@{ license = [ordered]@{ id = $package.license } })
        } else {
            $component["licenses"] = @([ordered]@{ license = [ordered]@{ name = $package.license } })
        }
    }
    if ($package.repositoryUrl) {
        $component["externalReferences"] = @(
            [ordered]@{ type = "vcs"; url = $package.repositoryUrl }
        )
    }
    $sbomComponents.Add([pscustomobject]$component)
}
foreach ($dependency in $webRuntime) {
    $purl = "pkg:npm/" + $dependency.name.Replace("@","%40") + "@" + $dependency.version
    $sbomComponents.Add([pscustomobject][ordered]@{
        "bom-ref" = $purl
        type = "library"
        name = $dependency.name
        version = $dependency.version
        purl = $purl
        licenses = @([ordered]@{ license = [ordered]@{ id = $dependency.license } })
        properties = @([ordered]@{ name = "file"; value = "Web/QuickLineOrbit/app.js" })
    })
}
foreach ($three in $threeComponents) {
    $fileProperties = @()
    foreach ($file in $three.files) {
        $fileProperties += [ordered]@{ name = ("file:sha256:" + $file.path); value = $file.sha256LfNormalized }
    }
    $component = [ordered]@{
        "bom-ref" = "vendored:" + $three.purl
        type = "library"
        name = $three.name
        version = $three.version
        purl = $three.purl
        licenses = @([ordered]@{ license = [ordered]@{ id = $three.license } })
        externalReferences = @(
            [ordered]@{ type = "vcs"; url = $three.upstreamRepository },
            [ordered]@{ type = "distribution"; url = ($three.upstreamRepository + "/tree/" + $three.upstreamTag) }
        )
        properties = @(
            [ordered]@{ name = "upstream:tag"; value = $three.upstreamTag },
            [ordered]@{ name = "upstream:commit"; value = $three.upstreamCommit },
            [ordered]@{ name = "purpose"; value = $three.purpose },
            [ordered]@{ name = "upgrade-policy"; value = $three.upgradePolicy }
        ) + $fileProperties
    }
    $sbomComponents.Add([pscustomobject]$component)
}
$sbomComponents.Add([pscustomobject][ordered]@{
        "bom-ref" = "vendored:" + $laVendored.purl
        type = "library"
        name = $laVendored.name
        version = $laVendored.version
        purl = $laVendored.purl
        licenses = @([ordered]@{ license = [ordered]@{ id = "MIT" } })
        externalReferences = @(
            [ordered]@{ type = "vcs"; url = ($laVendored.upstreamRepository + "/tree/" + $laVendored.upstreamCommit) }
        )
        properties = @(
            [ordered]@{ name = "upstream:tag"; value = $laVendored.upstreamTag },
            [ordered]@{ name = "upstream:commit"; value = $laVendored.upstreamCommit },
            [ordered]@{ name = "license-file"; value = $laVendored.licenseFile },
            [ordered]@{ name = "license-file:sha256"; value = $laVendored.licenseSha256 },
            [ordered]@{ name = "purpose"; value = $laVendored.purpose },
            [ordered]@{ name = "upgrade-policy"; value = $laVendored.upgradePolicy }
        )
    })
foreach ($payload in $nativePayloads) {
    $sbomComponents.Add([pscustomobject][ordered]@{
            "bom-ref" = "native:" + $payload.path
            type = "file"
            name = [IO.Path]::GetFileName($payload.path)
            hashes = @([ordered]@{ alg = "SHA-256"; content = $payload.sha256 })
            properties = @(
                [ordered]@{ name = "package"; value = $payload.package },
                [ordered]@{ name = "package-path"; value = $payload.path },
                [ordered]@{ name = "rid"; value = $payload.rid },
                [ordered]@{ name = "pe:machine"; value = $payload.peMachine },
                [ordered]@{ name = "bytes"; value = [string]$payload.bytes }
            )
        })
}

$metadataProperties = @(
    [ordered]@{ name = "profile"; value = $Profile },
    [ordered]@{ name = "commit"; value = $commit },
    [ordered]@{ name = "sdk"; value = $sdkVersion },
    [ordered]@{ name = "lock-files"; value = (($lockFiles | ForEach-Object { $_.path + "=" + $_.sha256 }) -join "; ") },
    [ordered]@{ name = "vulnerability-scan:performed"; value = if ($scan.performed) { "true" } else { "false" } },
    [ordered]@{ name = "vulnerability-scan:success"; value = if ($scan.success) { "true" } else { "false" } },
    [ordered]@{ name = "vulnerability-scan:vulnerable-package-count"; value = [string]$scan.vulnerablePackageCount },
    [ordered]@{ name = "vulnerability-scan:note"; value = $scan.note }
)
$sbom = [ordered]@{
    bomFormat = "CycloneDX"
    specVersion = "1.5"
    serialNumber = "urn:uuid:" + [guid]::NewGuid().ToString()
    version = 1
    metadata = [ordered]@{
        timestamp = $generatedUtc
        tools = @([ordered]@{ vendor = "UNCAD"; name = "Get-DependencyInventory.ps1"; version = "1.0" })
        component = [ordered]@{
            type = "application"
            "bom-ref" = "application:UNCAD"
            name = "UNCAD"
            version = $productVersion
        }
        properties = $metadataProperties
    }
    components = @($sbomComponents | ForEach-Object { $_ })
}
$sbomJson = $sbom | ConvertTo-Json -Depth 14
ConvertTo-Utf8NoBomFile (Join-Path $outputPath "sbom.cdx.json") $sbomJson

# Markdown summary
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("# UNCAD dependency inventory")
$lines.Add("")
$lines.Add("Generated: $generatedUtc / profile: **$Profile** / SDK: ``$sdkVersion`` / commit: ``$commit``")
$lines.Add("")
$lines.Add("Product: UNCAD $productVersion (file $productFileVersion), net48, AutoCAD 2022. Generated by ``scripts/Get-DependencyInventory.ps1``; machine-readable output: ``dependency-inventory.json`` and ``sbom.cdx.json``.")
$lines.Add("")
$lines.Add("## Lock files")
$lines.Add("")
$lines.Add("| File | SHA-256 |")
$lines.Add("|---|---|")
foreach ($lock in ($lockFiles | Sort-Object path)) { $lines.Add("| $($lock.path) | ``$($lock.sha256)`` |") }
$lines.Add("")
$directCount = @($packageInventory | Where-Object { $_.direct }).Count
$lines.Add("## NuGet packages ($($packageInventory.Count) total, $directCount direct)")
$lines.Add("")
$lines.Add("| Package | Version | Direct | Used by | Licence | Licence source |")
$lines.Add("|---|---|---|---|---|---|")
foreach ($package in $packageInventory) {
    $licence = if ($package.license) { $package.license -replace '\|', '/' } else { "unknown" }
    $source = if ($package.licenseSource) { $package.licenseSource } else { "unknown" }
    $usedBy = ($package.usedBy -join ", ") -replace '\|', '/'
    $lines.Add("| $($package.name) | $($package.version) | $(if ($package.direct) { 'yes' } else { 'no' }) | $usedBy | $licence | $source |")
}
$lines.Add("")
$lines.Add("## Native payloads (win-x64)")
$lines.Add("")
$lines.Add("| Payload | Package | PE machine | DLL | Bytes | SHA-256 |")
$lines.Add("|---|---|---|---|---|---|")
foreach ($payload in $nativePayloads) {
    $lines.Add("| $($payload.path) | $($payload.package) | $($payload.peMachine) | $($payload.isDll) | $($payload.bytes) | ``$($payload.sha256)`` |")
}
$lines.Add("")
$lines.Add("## Vendored and Web assets")
$lines.Add("")
$lines.Add("- three.js $($threeProvenance.upstream.npmVersion) (tag $($threeProvenance.upstream.tag), commit ``$($threeProvenance.upstream.commit)``), MIT; provenance: ``docs/three-js-provenance.json``. Verified files: $($threeFiles.Count).")
$lines.Add("- LA BatchPlot / PianNoCN $($laVendored.version), upstream ``$($laVendored.upstreamRepository)`` commit ``$($laVendored.upstreamCommit)``, MIT; licence file SHA-256 ``$($laVendored.licenseSha256)``.")
$webCount = $webAssets.Count
$lines.Add("- Web 3D JavaScript components in app.js: " + (($webRuntime | ForEach-Object { $_.name + "@" + $_.version + " (" + $_.license + ")" }) -join ", "))
$lines.Add("- Web assets under ``src/UNCAD/Web/QuickLineOrbit``: $webCount file(s); see ``webAssets`` in the JSON inventory.")
foreach ($platform in $platformDependencies) {
    $lines.Add("- Platform dependency: $($platform.name) ($($platform.provider); $($platform.redistribution)) — $($platform.purpose)")
}
$lines.Add("")
$lines.Add("## Vulnerability scan")
$lines.Add("")
if (-not $scan.performed) {
    $lines.Add("**Not run** for this inventory ($($scan.reason)). This report does not claim the absence of vulnerabilities.")
} elseif (-not $scan.success) {
    $lines.Add("**Scan attempted but did not complete successfully**: $($scan.error) (exit $($scan.exitCode)). Raw output: ``$($scan.rawFile)``. This report does not claim the absence of vulnerabilities.")
} else {
    $sources = if ($scan.sources.Count -gt 0) { $scan.sources -join ", " } else { "configured NuGet sources" }
    $lines.Add("NuGet audit executed ($($scan.command)) against: $sources. Vulnerable packages reported: **$($scan.vulnerablePackageCount)**.")
    if ($scan.vulnerablePackageCount -gt 0) {
        $lines.Add("")
        foreach ($vulnerability in $scan.vulnerablePackages) {
            $lines.Add("- $($vulnerability.id) $($vulnerability.resolvedVersion): $($vulnerability.severity) $($vulnerability.advisoryUrl)")
        }
    }
    $lines.Add("")
    $lines.Add("Raw scan output: ``$($scan.rawFile)``. Note: $($scan.note)")
}
$lines.Add("")
$lines.Add("## Limitations")
$lines.Add("")
foreach ($limitation in $inventory.limitations) { $lines.Add("- $limitation") }
$lines.Add("")
$markdown = ($lines -join "`r`n") + "`r`n"
ConvertTo-Utf8NoBomFile (Join-Path $outputPath "dependency-inventory.md") $markdown

Write-Host ("[deps] inventory: {0} packages ({1} direct), {2} native win-x64 payload(s), {3} web asset(s)" -f `
        $packageInventory.Count, $directCount, $nativePayloads.Count, $webAssets.Count) -ForegroundColor Green
Write-Host ("[deps] vulnerability scan: performed={0} success={1} vulnerable={2}" -f `
        $scan.performed, $scan.success, $scan.vulnerablePackageCount) -ForegroundColor Green
Write-Host ("[deps] wrote {0}" -f $outputPath) -ForegroundColor Green
exit 0
