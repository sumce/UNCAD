param(
    [string]$Configuration = "Release",
    [string]$AutoCADDir = "D:\Program Files\Autodesk\AutoCAD 2022",
    [switch]$SkipBundle,
    [switch]$NoRestore,
    # Hosted CI (no AutoCAD install): compile against Autodesk NuGet reference assemblies.
    [switch]$UseAutoCadNuGet
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if ($Configuration -ne "Release") {
    throw "Only the unified UNCAD Release configuration is supported."
}

$buildTarget = "$root\UNCAD.slnx"
$buildArgs = @(
    "build", $buildTarget, "-c", $Configuration,
    "-p:AutoCADDir=$AutoCADDir"
)
$cleanArgs = @("clean", $buildTarget, "-c", $Configuration,
    "-p:AutoCADDir=$AutoCADDir")
if ($UseAutoCadNuGet) {
    $buildArgs += "-p:UseAutoCadNuGet=true"
    $cleanArgs += "-p:UseAutoCadNuGet=true"
    Write-Host "Compile references: Autodesk NuGet (UseAutoCadNuGet=true)" -ForegroundColor Cyan
}
if ($NoRestore) { $buildArgs += "--no-restore" }
& dotnet $cleanArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& dotnet $buildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$outputDir = "$root\src\UNCAD\bin\$Configuration\net48"
$dll = Join-Path $outputDir "UNCAD.dll"
Write-Host "Build succeeded: $dll" -ForegroundColor Green

if (-not $SkipBundle) {
    $bundleDir = "$root\bundle\UNCAD.bundle"
    if (-not (Test-Path $bundleDir)) { New-Item -ItemType Directory -Path $bundleDir -Force | Out-Null }
    $outputDlls = @(Get-ChildItem "$outputDir\*.dll" -File)
    $outputDllNames = @($outputDlls | ForEach-Object { $_.Name })
    # Keep the bundle's DLL set identical to the verified build output. This removes
    # dependencies left by deleted features (for example the old OpenTK editor).
    Get-ChildItem "$bundleDir\*.dll" -File -ErrorAction SilentlyContinue |
        Where-Object { $outputDllNames -notcontains $_.Name } |
        Remove-Item -Force
    $outputDlls | Copy-Item -Destination $bundleDir -Force
    $webViewLoaderRelative = "runtimes\win-x64\native\WebView2Loader.dll"
    $webViewLoader = Join-Path $outputDir $webViewLoaderRelative
    if (-not (Test-Path -LiteralPath $webViewLoader -PathType Leaf)) {
        throw "WebView2 x64 loader is missing: $webViewLoader"
    }
    $bundleWebViewLoader = Join-Path $bundleDir $webViewLoaderRelative
    New-Item (Split-Path -Parent $bundleWebViewLoader) -ItemType Directory -Force | Out-Null
    Copy-Item -LiteralPath $webViewLoader -Destination $bundleWebViewLoader -Force

    # 3.8.0（D-059）：WebV（独立 WebView2 预览进程 UNCAD.Preview.exe）已整体删除；
    # 构建输出里残留的旧进程文件不进 bundle。D-078 的 Web 目录承载 U1U
    # 重建页。静态资源随包复制，按需开启本机服务。
    foreach ($stale in @("UNCAD.Preview.exe", "UNCAD.Preview.exe.config", "UNCAD.Preview.pdb")) {
        $stalePath = Join-Path $bundleDir $stale
        if (Test-Path -LiteralPath $stalePath) { Remove-Item -LiteralPath $stalePath -Recurse -Force }
    }

    $template = Join-Path $root "BOQ_Template.xlsx"
    if (-not (Test-Path -LiteralPath $template -PathType Leaf)) { throw "BOQ template is missing: $template" }
    Copy-Item -LiteralPath $template -Destination (Join-Path $bundleDir "BOQ_Template.xlsx") -Force
    $frameTemplate = Join-Path $outputDir "Resources\XFrameTemplate.dwg"
    if (-not (Test-Path -LiteralPath $frameTemplate -PathType Leaf)) { throw "xframe template is missing: $frameTemplate" }
    $bundleResources = Join-Path $bundleDir "Resources"
    if (-not (Test-Path $bundleResources)) { New-Item -ItemType Directory -Path $bundleResources -Force | Out-Null }
    Copy-Item -LiteralPath $frameTemplate -Destination (Join-Path $bundleResources "XFrameTemplate.dwg") -Force
    # D-078。U1U 的 Web 3D 静态资源由浏览器从本机服务加载。
    $webSource = Join-Path $outputDir "Web"
    if (-not (Test-Path (Join-Path $webSource "QuickLineOrbit\index.html") -PathType Leaf)) {
        throw "U1U preview page is missing: $webSource"
    }
    $bundleWeb = Join-Path $bundleDir "Web"
    if (Test-Path -LiteralPath $bundleWeb) { Remove-Item -LiteralPath $bundleWeb -Recurse -Force }
    Copy-Item -LiteralPath $webSource -Destination $bundleDir -Recurse -Force
    # D-062：LA 批量打印随包 PIA2/PIA3 绘图仪模板（AcadPlotterInstaller 在插件目录找 Plotters\），
    # 以及 MIT 许可要求的版权/许可声明。
    $plottersSource = Join-Path $outputDir "Plotters"
    if (-not (Test-Path (Join-Path $plottersSource "PIA2\LA_pdf.pc3") -PathType Leaf)) {
        throw "Batch plot PIA2 plotter template is missing: $plottersSource"
    }
    $bundlePlotters = Join-Path $bundleDir "Plotters"
    if (Test-Path -LiteralPath $bundlePlotters) { Remove-Item -LiteralPath $bundlePlotters -Recurse -Force }
    Copy-Item -LiteralPath $plottersSource -Destination $bundleDir -Recurse -Force
    $laLicense = Join-Path $root "vendor\la-batchplot\LICENSE"
    if (-not (Test-Path -LiteralPath $laLicense -PathType Leaf)) { throw "LA batch plot license is missing: $laLicense" }
    Copy-Item -LiteralPath $laLicense -Destination (Join-Path $bundleDir "LICENSE-LA-BatchPlot.txt") -Force
    $bundlePayloadFiles = @(
        "PackageContents.xml", "UNCAD.dll", "NPOI.dll", "NPOI.OOXML.dll",
        "NPOI.OpenXml4Net.dll", "NPOI.OpenXmlFormats.dll",
        "ICSharpCode.SharpZipLib.dll", "BouncyCastle.Crypto.dll",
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
    $checksumPath = Join-Path $bundleDir "checksums.sha256"
    $actualPayloadFiles = @(Get-ChildItem -LiteralPath $bundleDir -File -Recurse |
        Where-Object { $_.FullName -ne $checksumPath } |
        ForEach-Object {
            $_.FullName.Substring($bundleDir.Length).TrimStart(
                [IO.Path]::DirectorySeparatorChar)
        })
    $missingPayloadFiles = @($bundlePayloadFiles | Where-Object {
        $actualPayloadFiles -notcontains $_
    })
    $unexpectedPayloadFiles = @($actualPayloadFiles | Where-Object {
        $bundlePayloadFiles -notcontains $_
    })
    if ($missingPayloadFiles.Count -gt 0) {
        throw "Bundle payload is missing: $($missingPayloadFiles -join ', ')"
    }
    if ($unexpectedPayloadFiles.Count -gt 0) {
        throw "Unexpected bundle payload file: $($unexpectedPayloadFiles -join ', ')"
    }
    $checksumLines = @($bundlePayloadFiles | Sort-Object | ForEach-Object {
        $relative = $_
        $fullPath = Join-Path $bundleDir $relative
        "{0}  {1}" -f (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash,
            $relative.Replace('\', '/')
    })
    [IO.File]::WriteAllLines($checksumPath, $checksumLines,
        (New-Object Text.UTF8Encoding($false)))
    Write-Host "Bundle updated: $bundleDir" -ForegroundColor Green
    Write-Host "Run release.ps1 to create the complete installer ZIP; users start with setup.bat." -ForegroundColor Yellow
}
