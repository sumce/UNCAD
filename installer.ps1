[CmdletBinding()]
param(
    [ValidateSet("Menu", "InstallUser", "InstallAll", "VerifyUser", "VerifyAll", "VerifyPackage", "UninstallUser", "UninstallAll")]
    [string]$Mode = "Menu",
    [switch]$ElevatedChild,
    # CI package verification: validate the bundle/checksums even when AutoCAD
    # 2022 is not installed on the runner. Never used for Install modes.
    [switch]$SkipAutoCadCheck
)

$ErrorActionPreference = "Stop"
# Windows PowerShell 5.1 may inherit a PowerShell 7 module path from the launcher.
# Load its own hash cmdlet so a missing module cannot mislabel a valid installation.
if ($PSVersionTable.PSEdition -eq "Desktop") {
    Import-Module (Join-Path $PSHOME "Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1") -ErrorAction Stop
}
$ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$SourceBundle = Join-Path $ScriptRoot "bundle\UNCAD.bundle"
$UserBundle = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\UNCAD.bundle"
$MachineBundle = Join-Path $env:ProgramData "Autodesk\ApplicationPlugins\UNCAD.bundle"
$LogPath = Join-Path $env:TEMP ("UNCAD-Setup-{0}.log" -f (Get-Date -Format "yyyyMMdd-HHmmss"))

function Write-SetupLog {
    param([string]$Message, [ConsoleColor]$Color = [ConsoleColor]::Gray)
    $line = "[{0}] {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
    Write-Host $Message -ForegroundColor $Color
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-BundleChecksums {
    param([string]$BundlePath, [string[]]$AllowedPayloadFiles, [string[]]$RecoveryImages)
    $checksumPath = Join-Path $BundlePath "checksums.sha256"
    if (-not (Test-Path $checksumPath -PathType Leaf)) {
        throw "Bundle checksum manifest is missing: checksums.sha256"
    }

    $root = [IO.Path]::GetFullPath($BundlePath).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $expected = @{}
    $lineNumber = 0
    foreach ($line in [IO.File]::ReadAllLines($checksumPath)) {
        $lineNumber++
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line -notmatch '^(?<hash>[0-9A-Fa-f]{64})  (?<path>.+)$') {
            throw "Invalid checksum entry at line $lineNumber."
        }
        $relative = $Matches.path.Replace('/', [IO.Path]::DirectorySeparatorChar)
        if ([IO.Path]::IsPathRooted($relative) -or @($relative.Split([IO.Path]::DirectorySeparatorChar)) -contains '..') {
            throw "Unsafe checksum path at line $lineNumber."
        }
        $fullPath = [IO.Path]::GetFullPath((Join-Path $BundlePath $relative))
        if (-not $fullPath.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Checksum path escapes the bundle at line $lineNumber."
        }
        if ($expected.ContainsKey($relative)) { throw "Duplicate checksum entry: $relative" }
        if (-not (Test-Path $fullPath -PathType Leaf)) { throw "Checksummed file is missing: $relative" }
        $actualHash = (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash
        if ($actualHash -ne $Matches.hash) { throw "SHA-256 mismatch: $relative" }
        $expected[$relative] = $true
    }

    $actualFiles = @(Get-ChildItem -LiteralPath $BundlePath -File -Recurse |
        Where-Object { $_.FullName -ne $checksumPath -and $RecoveryImages -notcontains $_.FullName })
    foreach ($file in $actualFiles) {
        $relative = $file.FullName.Substring($root.Length)
        if ($AllowedPayloadFiles -notcontains $relative) {
            throw "Unexpected bundle payload file: $relative"
        }
        if (-not $expected.ContainsKey($relative)) { throw "File is missing from checksums.sha256: $relative" }
    }
    if ($expected.Count -ne $actualFiles.Count) { throw "Bundle checksum file count mismatch." }
}

function Get-AutoCAD2022Path {
    $candidates = New-Object System.Collections.Generic.List[string]
    $roots = @(
        "HKLM:\SOFTWARE\Autodesk\AutoCAD\R24.1",
        "HKLM:\SOFTWARE\WOW6432Node\Autodesk\AutoCAD\R24.1"
    )
    foreach ($root in $roots) {
        if (-not (Test-Path $root)) { continue }
        foreach ($key in Get-ChildItem $root -Recurse -ErrorAction SilentlyContinue) {
            $location = (Get-ItemProperty $key.PSPath -ErrorAction SilentlyContinue).AcadLocation
            if (-not [string]::IsNullOrWhiteSpace($location)) { $candidates.Add($location.Trim()) }
        }
    }
    $candidates.Add((Join-Path $env:ProgramFiles "Autodesk\AutoCAD 2022"))
    $programFilesX86 = [Environment]::GetEnvironmentVariable("ProgramFiles(x86)")
    if ($programFilesX86) { $candidates.Add((Join-Path $programFilesX86 "Autodesk\AutoCAD 2022")) }
    foreach ($path in $candidates | Select-Object -Unique) {
        if (Test-Path (Join-Path $path "acad.exe")) { return $path }
    }
    return $null
}

function Assert-PackageCommands {
    param([string[]]$DeclaredCommands, [string]$AppVersion, [switch]$ExistingInstallation)
    $duplicateCommands = @($DeclaredCommands | Group-Object |
        Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
    if ($duplicateCommands.Count -gt 0) {
        throw "Package declares duplicate public commands: $($duplicateCommands -join ', ')"
    }
    # Only an installed copy or its backup can predate XSEARCH, XWORK or the 4.0 review commands. The package,
    # new stage and replacement still require the full CommandIds.Registered set.
    $priorVersion = $null
    $knownInstall = $ExistingInstallation -and
        [Version]::TryParse(($AppVersion -replace '-dev$', ''), [ref]$priorVersion)
    $beforeSearch = $knownInstall -and $priorVersion -lt [Version]'3.10.2'
    $beforeWork = $knownInstall -and $priorVersion -lt [Version]'3.10.4'
    $beforeReview = $knownInstall -and $priorVersion -lt [Version]'4.0.0'
    $beforeAi = $knownInstall -and $priorVersion -lt [Version]'4.0.9'
    $expectedCommands = @(
        "U1L", "U1LX", "U1UL", "U13D", "U1D", "U1DT", "U1R", "U1B", "U1Q1", "U1Q2", "U1Q4", "U1F", "U1U", "U1S", "U1C", "U1C20", "U1C25", "U1C38", "U1C51", "U1A", "U1SET", "U1DATA", "U1DWG", "U1PDF", "U1BP", "XLAYOUT", "XSEARCH", "XAI", "XWORK", "XTRACE", "XDIFF", "XCHECK", "XSTS", "Xmerge", "Xauto", "U1HELP", "UNC_LOGIN",
        "UNL", "UNLX", "UNR", "UNQ1", "UNQ2", "UNQ4", "UNADD")
    foreach ($requiredCommand in $expectedCommands) {
        if ($beforeAi -and $requiredCommand -eq "XAI") { continue }
        if ($beforeSearch -and $requiredCommand -eq "XSEARCH") { continue }
        if ($beforeWork -and $requiredCommand -eq "XWORK") { continue }
        if ($beforeReview -and $requiredCommand -in "XTRACE", "XDIFF", "XCHECK") { continue }
        if ($DeclaredCommands -notcontains $requiredCommand) {
            throw "Package command-triggered loading is missing: $requiredCommand"
        }
    }
    $unexpectedCommands = @($DeclaredCommands | Where-Object { $expectedCommands -notcontains $_ })
    if ($unexpectedCommands.Count -gt 0) {
        $commandList = $unexpectedCommands -join ', '
        throw "Package declares unsupported public commands: $commandList"
    }
}

function Get-PackageInfo {
    param([string]$BundlePath, [switch]$AllowMissingChecksums, [switch]$ExistingInstallation, [string]$RecoveryDestination)
    if (-not (Test-Path $BundlePath -PathType Container)) { throw "Bundle folder not found: $BundlePath" }
    $manifestPath = Join-Path $BundlePath "PackageContents.xml"
    if (-not (Test-Path $manifestPath -PathType Leaf)) { throw "PackageContents.xml is missing." }
    [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
    $package = $manifest.ApplicationPackage
    if ($null -eq $package) { throw "PackageContents.xml has no ApplicationPackage root." }
    $entries = @($package.Components.ComponentEntry)
    $requirements = $package.Components.RuntimeRequirements
    if ($entries.Count -eq 0) { throw "PackageContents.xml has no ComponentEntry." }
    # D-062：包内现在有第二个组件（LA 批量打印）。命令契约只校验主 UNCAD.dll 组件，
    # 其余组件只校验模块文件存在，避免把 ZBP_* 兼容命令混进 U1 公开命令表。
    $entry = $entries | Where-Object {
        ([string]$_.ModuleName).Replace("/", "\").TrimStart([char[]]".\").Trim() -ieq "UNCAD.dll"
    } | Select-Object -First 1
    if ($null -eq $entry) { throw "PackageContents.xml has no UNCAD ComponentEntry." }
    if ($requirements.SeriesMin -ne "R24.1" -or $requirements.SeriesMax -ne "R24.1") {
        throw "This package is not restricted to AutoCAD 2022 (R24.1)."
    }
    if ([string]::IsNullOrWhiteSpace([string]$package.ProductCode) -or
        [string]::IsNullOrWhiteSpace([string]$package.UpgradeCode) -or
        $package.ProductCode -eq $package.UpgradeCode) {
        throw "Package product and upgrade identifiers are missing or invalid."
    }
    if ([string]$entry.LoadOnAutoCADStartup -ne "True" -or
        [string]$entry.LoadOnCommandInvocation -ne "True") {
        throw "Package must support both startup and command-triggered loading."
    }
    $declaredCommands = @($entry.Commands.Command | ForEach-Object { [string]$_.Global })
    Assert-PackageCommands -DeclaredCommands $declaredCommands -AppVersion $package.AppVersion `
        -ExistingInstallation:$ExistingInstallation
    $moduleRelative = ([string]$entry.ModuleName).Replace("/", "\").TrimStart([char[]]".\")
    $modulePath = Join-Path $BundlePath $moduleRelative
    if (-not (Test-Path $modulePath -PathType Leaf)) { throw "Plugin module is missing: $moduleRelative" }
    foreach ($extraEntry in @($entries | Where-Object { $_ -ne $entry })) {
        $extraModule = ([string]$extraEntry.ModuleName).Replace("/", "\").TrimStart([char[]]".\")
        if ([string]::IsNullOrWhiteSpace($extraModule)) {
            throw "PackageContents.xml has a ComponentEntry without ModuleName."
        }
        if (-not (Test-Path (Join-Path $BundlePath $extraModule) -PathType Leaf)) {
            throw "Plugin module is missing: $extraModule"
        }
    }
    $payloadFiles = @(
        "PackageContents.xml",
        "UNCAD.dll", "NPOI.dll", "NPOI.OOXML.dll", "NPOI.OpenXml4Net.dll",
        "NPOI.OpenXmlFormats.dll", "ICSharpCode.SharpZipLib.dll", "BouncyCastle.Crypto.dll",
        "EmbedIO.dll", "Swan.Lite.dll", "System.ValueTuple.dll",
        "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
        "Microsoft.Web.WebView2.Wpf.dll", "runtimes\win-x64\native\WebView2Loader.dll",
        "Wpf.Ui.dll", "Wpf.Ui.Abstractions.dll",
        "UNCAD.BatchPlot.dll", "PianNoCN.dll", "Newtonsoft.Json.dll",
        "PdfSharp.dll", "PdfSharp.Charting.dll", "QRCoder.dll",
        "Docnet.Core.dll", "pdfium.dll",
        "System.Resources.Extensions.dll", "System.Memory.dll",
        "System.Buffers.dll", "System.Numerics.Vectors.dll",
        "System.Runtime.CompilerServices.Unsafe.dll",
        "LICENSE-LA-BatchPlot.txt",
        "Plotters\README.md",
        "Plotters\PIA2\LA_dwf.pc3", "Plotters\PIA2\LA_jpg.pc3",
        "Plotters\PIA2\LA_pdf.pc3", "Plotters\PIA2\LA_png.pc3",
        "Plotters\PIA2\PMP Files\LA_dwf.pmp",
        "Plotters\PIA2\PMP Files\LA_jpg.pmp",
        "Plotters\PIA2\PMP Files\LA_pdf.pmp",
        "Plotters\PIA2\PMP Files\LA_png.pmp",
        "Plotters\PIA3\LA_pdf.pc3",
        "Plotters\PIA3\PMP Files\LA_pdf.pmp",
        "BOQ_Template.xlsx", "Resources\XFrameTemplate.dwg",
        "Web\QuickLineOrbit\index.html", "Web\QuickLineOrbit\styles.css",
        "Web\QuickLineOrbit\app.js", "Web\QuickLineOrbit\LICENSE-Web.txt", "Web\QuickLineOrbit\vendor\three\LICENSE.txt",
        "Web\QuickLineOrbit\vendor\three\OrbitControls.js", "Web\QuickLineOrbit\vendor\three\three.core.min.js",
        "Web\QuickLineOrbit\vendor\three\three.module.min.js"
    )
    foreach ($file in $payloadFiles) {
        if (-not (Test-Path (Join-Path $BundlePath $file) -PathType Leaf)) { throw "Required file is missing: $file" }
    }
    # 仅在中断恢复或回滚旧安装时识别其已预检的图片。新包、暂存与 Verify 仍严格校验全部文件。
    $recoveryImages = @()
    if ($ExistingInstallation -and $AllowMissingChecksums -and $RecoveryDestination) {
        $recoveryImages = @(Save-InstalledPlotAssets $BundlePath $RecoveryDestination -CheckOnly)
    }
    $checksumPath = Join-Path $BundlePath "checksums.sha256"
    if (Test-Path $checksumPath -PathType Leaf) {
        Assert-BundleChecksums $BundlePath $payloadFiles -RecoveryImages $recoveryImages
    }
    elseif (-not $AllowMissingChecksums) {
        throw "Bundle checksum manifest is missing: checksums.sha256"
    }
    $version = [string]$package.AppVersion
    $licenseMode = [string]$package.LicenseMode
    $licenseExpiresUtc = [string]$package.LicenseExpiresUtc
    if ($licenseMode -ne "Online") {
        throw "Only the unified online UNCAD package is supported."
    }
    if (-not [string]::IsNullOrWhiteSpace($licenseExpiresUtc)) {
        throw "Online package expiry must come from pro.key, not PackageContents.xml."
    }
    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($modulePath).FileVersion
    # Accept exact four-part patch versions such as 1.9.7.1; retain compatibility with three-part packages.
    # D-039 开发版通道：AppVersion 允许 X.Y.Z-dev，校验按去掉 -dev 的前三段
    # 与 DLL FileVersion 的前三段一致即可（第四位是自由递增的 dev 构建号）。
    $versionOk = ($fileVersion -eq $version) -or ($fileVersion -eq ($version + ".0"))
    if (-not $versionOk -and $version -like "*-dev") {
        $base = $version.Substring(0, $version.Length - 4)   # strip "-dev"
        $fileBase = ($fileVersion -split '\.')[0..2] -join '.'
        $versionOk = ($fileBase -eq $base)
    }
    if (-not $versionOk) {
        throw "Version mismatch: Package=$version, DLL=$fileVersion"
    }
    # Surface the service-pack suffix carried in the assembly's
    # informational version; AppVersion in PackageContents.xml stays numeric.
    $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($modulePath).ProductVersion
    $spSuffix = ""
    if ($productVersion -match "(SP\d+)") { $spSuffix = " " + $Matches[1] }
    [pscustomobject]@{
        Name = [string]$package.Name
        Version = ($version + $spSuffix)
        FileVersion = $fileVersion
        LicenseMode = $licenseMode
        LicenseExpiresUtc = $licenseExpiresUtc
        CustomerCode = [string]$package.CustomerCode
        LicenseeCompany = [string]$package.LicenseeCompany
        LicenseeName = [string]$package.LicenseeName
        ExpectedAuthorizationYears = [string]$package.ExpectedAuthorizationYears
        ModulePath = $modulePath
        BundlePath = $BundlePath
    }
}

function Compare-BundleFiles {
    param([string]$ExpectedRoot, [string]$ActualRoot)
    $expected = @(Get-ChildItem -LiteralPath $ExpectedRoot -File -Recurse)
    $actual = @(Get-ChildItem -LiteralPath $ActualRoot -File -Recurse)
    if ($expected.Count -ne $actual.Count) { throw "File count mismatch: expected $($expected.Count), found $($actual.Count)." }
    foreach ($sourceFile in $expected) {
        $relative = $sourceFile.FullName.Substring($ExpectedRoot.Length).TrimStart([IO.Path]::DirectorySeparatorChar)
        $targetFile = Join-Path $ActualRoot $relative
        if (-not (Test-Path $targetFile -PathType Leaf)) { throw "Installed file is missing: $relative" }
        $sourceHash = (Get-FileHash -LiteralPath $sourceFile.FullName -Algorithm SHA256).Hash
        $targetHash = (Get-FileHash -LiteralPath $targetFile -Algorithm SHA256).Hash
        if ($sourceHash -ne $targetHash) { throw "SHA-256 mismatch: $relative" }
    }
}

function Unblock-BundleFiles {
    param([string]$BundlePath)
    if (-not (Test-Path $BundlePath -PathType Container)) { return }
    Get-ChildItem -LiteralPath $BundlePath -File -Recurse -ErrorAction SilentlyContinue |
        Unblock-File -ErrorAction SilentlyContinue
}

function Assert-AutoCADClosed {
    if (Get-Process acad -ErrorAction SilentlyContinue) {
        throw "AutoCAD is running. Save all drawings and close AutoCAD before continuing."
    }
}

# 等待目录内所有文件可被独占打开：AutoCAD 退出后 DLL 句柄可能仍被短暂占用，
# 直接覆盖会失败并留下残缺安装目录。轮询直到锁释放或超时。
function Assert-TargetUnlocked {
    param([string]$Path, [int]$TimeoutSeconds = 180)
    if (-not (Test-Path $Path)) { return }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $blocked = $false
        try {
            $files = @(Get-ChildItem -LiteralPath $Path -Recurse -File -ErrorAction Stop)
        }
        catch {
            throw "无法检查安装目录：$Path。请确认目录存在且当前账户有读写权限。原因：$($_.Exception.Message)"
        }
        $files | ForEach-Object {
            try {
                $stream = [IO.File]::Open($_.FullName, [IO.FileMode]::Open,
                    [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
                $stream.Close()
            }
            catch [UnauthorizedAccessException] {
                throw "安装目录或文件没有读写权限：$($_.FullName)"
            }
            catch { $blocked = $true }
        }
        if (-not $blocked) { return }
        Start-Sleep -Seconds 5
    }
    throw "安装目录仍被其他程序占用：$Path。请关闭 AutoCAD 及占用该目录的程序后重试。"
}

function Assert-NoScopeConflict {
    param([ValidateSet("User", "Machine")][string]$Scope)
    $other = if ($Scope -eq "User") { $MachineBundle } else { $UserBundle }
    if (Test-Path $other) {
        throw "Another UNCAD installation exists at $other. Uninstall it first to avoid duplicate AutoCAD loading."
    }
}

# D-062：旧版曾在 DLL 旁创建两类用户图片。仅在旧目录即将清理时保留，
# 不改变暂存目录、发行包清单和卸载行为。整目录同卷移动可保留原 ACL 及附带文件。
function Save-InstalledPlotAssets {
    param([string]$BundlePath, [string]$Destination, [switch]$CheckOnly, [ref]$SavedArchive)

    if ($Destination -notin @($UserBundle, $MachineBundle) -or
        ($BundlePath -ne $Destination -and $BundlePath -notmatch ('^' + [regex]::Escape($Destination) + '\.backup\.[0-9]{14}$'))) {
        throw "Invalid UNCAD installation path for signature preservation."
    }
    if (-not [IO.Directory]::Exists($BundlePath)) { return }
    $bundle = [IO.DirectoryInfo]::new($BundlePath)
    $link = [IO.FileAttributes]::ReparsePoint
    if (($bundle.Attributes -band $link) -or ($bundle.Parent.Attributes -band $link)) {
        throw "Cannot preserve signatures through a directory link."
    }
    $folders = @($bundle.GetFileSystemInfos() | Where-Object { $_.Name -in @('签名', '签章') })
    if (-not $folders.Count) { return }
    foreach ($marker in 'PackageContents.xml', 'UNCAD.dll', 'UNCAD.BatchPlot.dll') {
        $path = Join-Path $BundlePath $marker
        if (-not [IO.File]::Exists($path) -or ([IO.File]::GetAttributes($path) -band $link)) {
            throw "Cannot identify the previous UNCAD installation. Its signature folders were preserved in place."
        }
    }

    $files = @{}
    foreach ($folder in $folders) {
        if ($folder -isnot [IO.DirectoryInfo] -or ($folder.Attributes -band $link)) {
            throw "Signature folders must be ordinary directories."
        }
        foreach ($file in $folder.GetFileSystemInfos()) {
            if ($file -isnot [IO.FileInfo] -or ($file.Attributes -band $link)) {
                throw "Move nested directories or links out of the signature folders before upgrading."
            }
            $files[(Join-Path $folder.Name $file.Name)] = $file.FullName
        }
    }
    if (-not $files.Count) { return }

    # 机器级只保留在原机器级父目录，绝不复制到提权账户的个人库。
    $data = if ($Destination -eq $UserBundle) { Join-Path $env:APPDATA 'AcadBatchPlot' } else { $bundle.Parent.FullName }
    $archive = Join-Path $data 'UNCAD-PlotAssets'
    foreach ($dir in $data, $archive) {
        if ([IO.Directory]::Exists($dir) -and ([IO.File]::GetAttributes($dir) -band $link)) {
            throw "Signature archive cannot be a directory link."
        }
    }
    if ($CheckOnly) {
        return $files.Values | Where-Object { [IO.Path]::GetExtension($_) -in '.png','.jpg','.jpeg','.bmp','.gif','.tif','.tiff' }
    }

    $target = Join-Path $archive ([guid]::NewGuid().ToString('N'))
    $hashes = @{}
    foreach ($name in $files.Keys) {
        $hashes[$name] = (Get-FileHash -LiteralPath $files[$name] -Algorithm SHA256 -ErrorAction Stop).Hash
    }
    [void][IO.Directory]::CreateDirectory($target)
    $moved = @()
    try {
        foreach ($folder in $folders) {
            $to = Join-Path $target $folder.Name
            [IO.Directory]::Move($folder.FullName, $to)
            $moved += $folder.Name
        }
        foreach ($name in $hashes.Keys) {
            $hash = (Get-FileHash -LiteralPath (Join-Path $target $name) -Algorithm SHA256 -ErrorAction Stop).Hash
            if (-not $hash -or $hash -ne $hashes[$name]) { throw "Signature archive verification failed." }
        }
        Write-SetupLog "Previous UNCAD signature folders preserved and verified: $target" DarkGray
        if ($SavedArchive) { $SavedArchive.Value = $target }
    }
    catch {
        $failure = $_
        foreach ($name in $moved) {
            try { [IO.Directory]::Move((Join-Path $target $name), (Join-Path $BundlePath $name)) }
            catch { throw "Signature rollback incomplete. Preserve $target and $BundlePath. $($_.Exception.Message)" }
        }
        throw $failure
    }
}

function Recover-InterruptedInstall {
    param([string]$Parent, [string]$Destination)

    # 进程中断可能留下 installing/backup 目录；先恢复可验证的目录，再清理残留。
    $candidates = @(
        Get-ChildItem -LiteralPath $Parent -Directory -Filter "UNCAD.bundle.installing.*" -ErrorAction SilentlyContinue
        Get-ChildItem -LiteralPath $Parent -Directory -Filter "UNCAD.bundle.backup.*" -ErrorAction SilentlyContinue
    ) | Sort-Object LastWriteTime -Descending
    if ($candidates.Count -eq 0) { return }

    $destinationValid = $false
    if (Test-Path $Destination) {
        try {
            Get-PackageInfo $Destination -AllowMissingChecksums -ExistingInstallation -RecoveryDestination $Destination | Out-Null
            $destinationValid = $true
        }
        catch { }
    }
    if (-not $destinationValid) {
        foreach ($candidate in $candidates) {
            try {
                $allowMissing = $candidate.Name -like "UNCAD.bundle.backup.*"
                Get-PackageInfo $candidate.FullName `
                    -AllowMissingChecksums:$allowMissing -ExistingInstallation:$allowMissing -RecoveryDestination $Destination | Out-Null
                if (Test-Path $Destination) {
                    Assert-TargetUnlocked $Destination 60
                    Save-InstalledPlotAssets $Destination $Destination
                    Remove-Item -LiteralPath $Destination -Recurse -Force
                }
                Move-Item -LiteralPath $candidate.FullName -Destination $Destination
                Get-PackageInfo $Destination `
                    -AllowMissingChecksums:$allowMissing -ExistingInstallation:$allowMissing -RecoveryDestination $Destination | Out-Null
                Write-SetupLog "Recovered interrupted installation from $($candidate.Name)." Yellow
                $destinationValid = $true
                break
            }
            catch {
                Write-SetupLog "Ignored invalid recovery candidate $($candidate.FullName): $($_.Exception.Message)" DarkYellow
            }
        }
    }

    if ($destinationValid) {
        foreach ($candidate in $candidates) {
            if (Test-Path $candidate.FullName) {
                try {
                    if ($candidate.Name -like "UNCAD.bundle.backup.*") {
                        Save-InstalledPlotAssets $candidate.FullName $Destination
                    }
                    Remove-Item -LiteralPath $candidate.FullName -Recurse -Force
                }
                catch { Write-SetupLog "Could not remove stale installer directory $($candidate.FullName): $($_.Exception.Message)" DarkYellow }
            }
        }
    }
}

# 清除 AutoCAD 的按需加载命令注册缓存(HKCU/HKLM 下各配置文件的
# Applications\UNCAD 键)。历次安装/升级会在这里累积陈旧命令条目,
# 导致新命令"未知命令"或已删除命令仍可调用;删除后下次启动
# AutoCAD 会依据 bundle 重新生成干净的缓存。
function Clear-CommandRegistrationCache {
    $removed = 0
    foreach ($hive in @("HKCU:", "HKLM:")) {
        # Cover both the native and the WOW6432Node (32-bit) registry views so a
        # stale cache written under either view cannot survive the upgrade.
        $rootPaths = @(
            (Join-Path $hive "SOFTWARE\Autodesk\AutoCAD"),
            (Join-Path $hive "SOFTWARE\WOW6432Node\Autodesk\AutoCAD")
        )
        foreach ($rootPath in $rootPaths) {
            $releases = Get-ChildItem $rootPath `
                -ErrorAction SilentlyContinue
            foreach ($release in $releases) {
                $versions = Get-ChildItem $release.PSPath -ErrorAction SilentlyContinue
                foreach ($version in $versions) {
                    $cacheKey = Join-Path $version.PSPath "Applications\UNCAD"
                    if (-not (Test-Path $cacheKey)) { continue }
                    try {
                        Remove-Item -LiteralPath $cacheKey -Recurse -Force `
                            -ErrorAction Stop
                        $removed++
                        Write-SetupLog "Cleared stale command registration cache: $cacheKey" DarkGray
                    }
                    catch {
                        Write-SetupLog ("Could not clear command cache " + $cacheKey `
                            + " ( HKLM needs administrator): $($_.Exception.Message)") DarkYellow
                    }
                }
            }
        }
    }
    if ($removed -eq 0) {
        Write-SetupLog "No stale command registration cache found." DarkGray
    }
}

function Install-Bundle {
    param([ValidateSet("User", "Machine")][string]$Scope)
    Assert-AutoCADClosed
    $cadPath = Get-AutoCAD2022Path
    if (-not $cadPath) { throw "AutoCAD 2022 was not detected. Installation stopped." }
    Assert-NoScopeConflict $Scope
    Unblock-BundleFiles $SourceBundle
    $sourceInfo = Get-PackageInfo $SourceBundle
    $destination = if ($Scope -eq "User") { $UserBundle } else { $MachineBundle }
    $parent = Split-Path -Parent $destination
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    Save-InstalledPlotAssets $destination $destination -CheckOnly | Out-Null
    Recover-InterruptedInstall $parent $destination
    Assert-TargetUnlocked $destination
    $stage = Join-Path $parent ("UNCAD.bundle.installing." + $PID)
    $backup = Join-Path $parent ("UNCAD.bundle.backup." + (Get-Date -Format "yyyyMMddHHmmss"))
    $savedArchive = $null
    $oldMoved = $false
    $newPlaced = $false
    Write-SetupLog "Package: $($sourceInfo.Name) $($sourceInfo.Version)" Cyan
    Write-SetupLog "AutoCAD 2022: $cadPath" Cyan
    Write-SetupLog "Target: $destination" Cyan
    try {
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
        New-Item -ItemType Directory -Path $stage -Force | Out-Null
        Copy-Item -Path (Join-Path $SourceBundle "*") -Destination $stage -Recurse -Force
        Unblock-BundleFiles $stage
        Get-PackageInfo $stage | Out-Null
        Compare-BundleFiles $SourceBundle $stage
        Write-SetupLog "Staged files passed manifest, version, and SHA-256 validation." Green
        if (Test-Path $destination) {
            Move-Item -LiteralPath $destination -Destination $backup
            $oldMoved = $true
            Write-SetupLog "Previous installation backed up." DarkGray
        }
        Move-Item -LiteralPath $stage -Destination $destination
        $newPlaced = $true
        Unblock-BundleFiles $destination
        Get-PackageInfo $destination | Out-Null
        Compare-BundleFiles $SourceBundle $destination
        if ($oldMoved -and (Test-Path $backup)) {
            Save-InstalledPlotAssets $backup $destination -SavedArchive ([ref]$savedArchive)
            Remove-Item -LiteralPath $backup -Recurse -Force
        }
        Write-SetupLog "INSTALLATION SUCCESSFUL: UNCAD $($sourceInfo.Version)" Green
        Write-SetupLog "Downloaded-file security marks were removed from the installed bundle." Green
        Write-SetupLog $(if ($Scope -eq "User") {
            "Scope: current Windows user only. Use InstallAll on shared computers."
        } else { "Scope: all Windows users on this computer." }) Cyan
        Write-SetupLog "Restart AutoCAD 2022. The UNCAD tab registers automatically; use AutoCAD RIBBON if hidden." Green
        Clear-CommandRegistrationCache
    }
    catch {
        $failure = $_
        $rollbackErrors = New-Object System.Collections.Generic.List[string]
        try {
            if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop }
        }
        catch { $rollbackErrors.Add("清理临时目录失败：$($_.Exception.Message)") }
        if ($newPlaced -and (Test-Path $destination)) {
            try { Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction Stop }
            catch { $rollbackErrors.Add("清理新安装目录失败：$($_.Exception.Message)") }
        }
        if ($oldMoved -and (Test-Path $backup)) {
            try {
                Assert-TargetUnlocked $backup 60
                # 校验已通过，但清理旧备份失败时，旧插件仍依赖 DLL 旁的原路径。
                if ($savedArchive) {
                    foreach ($folder in '签名', '签章') {
                        $from = Join-Path $savedArchive $folder
                        if ([IO.Directory]::Exists($from)) {
                            [IO.Directory]::Move($from, (Join-Path $backup $folder))
                        }
                    }
                }
                if (Test-Path $destination) {
                    Assert-TargetUnlocked $destination 60
                    Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction Stop
                }
                Move-Item -LiteralPath $backup -Destination $destination -ErrorAction Stop
                Get-PackageInfo $destination -AllowMissingChecksums -ExistingInstallation -RecoveryDestination $Destination | Out-Null
                Write-SetupLog "Previous installation was restored and verified." Yellow
            }
            catch { $rollbackErrors.Add("回滚失败：$($_.Exception.Message)") }
        }
        if ($rollbackErrors.Count -gt 0) {
            $details = $rollbackErrors -join "；"
            Write-SetupLog "安装失败且回滚未完成：$details" Red
            throw "安装失败：$($failure.Exception.Message)。$details"
        }
        throw $failure
    }
}

function Verify-Bundle {
    param([ValidateSet("User", "Machine", "Package")][string]$Scope)
    $path = if ($Scope -eq "User") { $UserBundle } elseif ($Scope -eq "Machine") { $MachineBundle } else { $SourceBundle }
    $info = Get-PackageInfo $path -ExistingInstallation:($Scope -ne "Package")
    if ($Scope -ne "Package") {
        $source = Get-PackageInfo $SourceBundle
        if ($info.FileVersion -ne $source.FileVersion) {
            throw "Installed version $($info.FileVersion) differs from package version $($source.FileVersion)."
        }
        Compare-BundleFiles $SourceBundle $path
    }
    $cadPath = Get-AutoCAD2022Path
    if (-not $cadPath -and -not $SkipAutoCadCheck) {
        throw "Bundle is valid, but AutoCAD 2022 was not detected."
    }
    Write-SetupLog "VERIFICATION PASSED: $($info.Name) $($info.Version)" Green
    Write-SetupLog "Files: $(@(Get-ChildItem $path -File -Recurse).Count), all SHA-256 checks passed." Green
    if ($cadPath) { Write-SetupLog "AutoCAD 2022: $cadPath" Green }
    else { Write-SetupLog "AutoCAD 2022: not detected (package check only)." Yellow }
    Write-SetupLog "Location: $path" Cyan
}

function Uninstall-Bundle {
    param([ValidateSet("User", "Machine")][string]$Scope)
    Assert-AutoCADClosed
    $destination = if ($Scope -eq "User") { $UserBundle } else { $MachineBundle }
    if (-not (Test-Path $destination)) {
        Write-SetupLog "UNCAD is not installed at: $destination" Yellow
    }
    else {
        Assert-TargetUnlocked $destination
        Remove-Item -LiteralPath $destination -Recurse -Force
        if (Test-Path $destination) { throw "Uninstall verification failed: folder still exists." }
    }
    Clear-CommandRegistrationCache
    Write-SetupLog "UNINSTALLATION CLEANUP COMPLETE: $destination" Green
}

function Invoke-ElevatedMode {
    param([string]$RequestedMode)
    $powershell = Join-Path $PSHOME "powershell.exe"
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -Mode ' + $RequestedMode + ' -ElevatedChild'
    Write-SetupLog "Requesting Administrator permission for $RequestedMode..." Yellow
    $process = Start-Process -FilePath $powershell -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Elevated operation failed or was cancelled (exit $($process.ExitCode))." }
}

function Get-InstalledLabel {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return "Not installed" }
    try {
        return "Installed " + (Get-PackageInfo $Path -AllowMissingChecksums -ExistingInstallation).Version
    }
    catch { return "Invalid installation" }
}

function Pause-Setup {
    Write-Host ""
    [void](Read-Host "Press Enter to continue")
}

function Show-Menu {
    while ($true) {
        Clear-Host
        $packageLabel = try { $p = Get-PackageInfo $SourceBundle; "$($p.Name) $($p.Version)" } catch { "INVALID PACKAGE" }
        $cad = Get-AutoCAD2022Path
        Write-Host "============================================================" -ForegroundColor DarkCyan
        Write-Host " UNCAD Setup - UNSIAO.Ltd" -ForegroundColor Cyan
        Write-Host "============================================================" -ForegroundColor DarkCyan
        Write-Host "Package      : $packageLabel"
        Write-Host "AutoCAD 2022 : $(if ($cad) { $cad } else { 'Not detected' })"
        Write-Host "Current user : $(Get-InstalledLabel $UserBundle)"
        Write-Host "All users    : $(Get-InstalledLabel $MachineBundle)"
        Write-Host "AutoCAD open : $([bool](Get-Process acad -ErrorAction SilentlyContinue))"
        Write-Host "Log          : $LogPath" -ForegroundColor DarkGray
        Write-Host ""
        Write-Host "  1. Install or repair for current user (recommended)"
        Write-Host "  2. Verify current-user installation"
        Write-Host "  3. Install or repair for all users (Administrator)"
        Write-Host "  4. Verify release package"
        Write-Host "  5. Uninstall current-user installation"
        Write-Host "  6. Uninstall all-users installation (Administrator)"
        Write-Host "  0. Exit"
        Write-Host ""
        $choice = Read-Host "Select"
        try {
            switch ($choice) {
                "1" { Install-Bundle User }
                "2" { Verify-Bundle User }
                "3" { if (Test-IsAdministrator) { Install-Bundle Machine } else { Invoke-ElevatedMode InstallAll } }
                "4" { Verify-Bundle Package }
                "5" { Uninstall-Bundle User }
                "6" { if (Test-IsAdministrator) { Uninstall-Bundle Machine } else { Invoke-ElevatedMode UninstallAll } }
                "0" { return }
                default { Write-SetupLog "Unknown selection: $choice" Yellow }
            }
        }
        catch { Write-SetupLog ("FAILED: " + $_.Exception.Message) Red }
        Pause-Setup
    }
}

try {
    switch ($Mode) {
        "Menu" { Show-Menu }
        "InstallUser" { Install-Bundle User }
        "InstallAll" { if (Test-IsAdministrator) { Install-Bundle Machine } elseif ($ElevatedChild) { throw "Administrator permission was not granted." } else { Invoke-ElevatedMode InstallAll } }
        "VerifyUser" { Verify-Bundle User }
        "VerifyAll" { Verify-Bundle Machine }
        "VerifyPackage" { Verify-Bundle Package }
        "UninstallUser" { Uninstall-Bundle User }
        "UninstallAll" { if (Test-IsAdministrator) { Uninstall-Bundle Machine } elseif ($ElevatedChild) { throw "Administrator permission was not granted." } else { Invoke-ElevatedMode UninstallAll } }
    }
    exit 0
}
catch {
    Write-SetupLog ("FAILED: " + $_.Exception.Message) Red
    Write-SetupLog "Details were written to: $LogPath" Yellow
    exit 1
}
