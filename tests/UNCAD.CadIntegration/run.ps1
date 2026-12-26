param(
    [string]$AutoCADDir = 'D:\Program Files\Autodesk\AutoCAD 2022',
    [string]$InputDrawing,
    [string]$Command = 'UNCAD_COLOR_SELFTEST',
    # test-package.ps1 builds only the fixture once. In package mode never
    # overlay a locally built plugin or use a developer's working drawing.
    [string]$PackageBundle,
    [hashtable]$ReportPaths = @{}
)
$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$repoRoot = (Resolve-Path (Join-Path $projectDir '..\..')).Path
if ($PackageBundle) {
    $PackageBundle = (Resolve-Path -LiteralPath $PackageBundle).ProviderPath
    $InputDrawing = Join-Path $PackageBundle 'Resources\XFrameTemplate.dwg'
} elseif ([string]::IsNullOrWhiteSpace($InputDrawing)) {
    # 表格填充自检的夹具会"从当前图纸里取那张 13×6 的 BOQ 表"当模板用：
    # 它必须在出厂图框模板上跑。默认的 UNCAD.dwg 是真实客户图纸，里面也可能有
    # 13×6 的表，于是会走出误导性的"生成行高不对"报错（见 RELEASE-2.6.4）。
    # 注意：PowerShell 5.1 不支持 "$x = if (...) {...} else {...}" 表达式写法。
    # 图框迁移/夹具自检（#38）自带合成旧图框与表格，只需要模板图纸作底图，
    # 不依赖客户图纸 UNCAD.dwg。
    if ($Command -eq 'UNCAD_TABLE_FILL_SELFTEST' -or
        $Command -eq 'UNCAD_RESERVE_LOCATE_SELFTEST' -or
        $Command -eq 'UNCAD_BATCHPLOT_SAFETY_SELFTEST' -or
        $Command -eq 'UNCAD_XSEARCH_SELFTEST' -or
        $Command -eq 'UNCAD_XWORK_SELFTEST' -or
        $Command -eq 'UNCAD_TRACE_SELFTEST' -or
        $Command -eq 'UNCAD_TRACE_BATCH_SELFTEST' -or
        $Command -eq 'UNCAD_LINEENTRY_SELFTEST' -or
        $Command -eq 'UNCAD_XFRAME_SELFTEST' -or
        $Command -eq 'UNCAD_XFRAME_FIXTURE_SAVE' -or
        $Command -eq 'UNCAD_BENCHMARK_SELFTEST' -or
        $Command -eq 'UNCAD_XLAYOUT_BENCHMARK' -or
        $Command -eq 'UNCAD_XLAYOUT_SELFTEST' -or
        $Command -eq 'UNCAD_XLAYOUT_GEOMETRY_SELFTEST') {
        $InputDrawing = Join-Path $repoRoot 'src\UNCAD\bin\Release\net48\Resources\XFrameTemplate.dwg'
    } else {
        $InputDrawing = Join-Path $repoRoot 'UNCAD.dwg'
    }
}
$console = Join-Path $AutoCADDir 'accoreconsole.exe'
$project = Join-Path $projectDir 'UNCAD.CadIntegration.csproj'
$assembly = Join-Path $projectDir 'bin\Release\net48\UNCAD.CadIntegration.dll'
if (!(Test-Path -LiteralPath $console)) { throw "AutoCAD Core Console not found: $console" }

if (!$PackageBundle) {
    dotnet build $project -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'CAD integration fixture build failed.' }
}
# 图纸存在性放在构建之后：图框模板来自 Release 构建输出，首次运行才拿得到。
if (!(Test-Path -LiteralPath $InputDrawing)) { throw "Input drawing not found: $InputDrawing" }

$runId = [Guid]::NewGuid().ToString('N')
$tempDir = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$runDir = Join-Path $tempDir "uncad-cad-$runId"
$profileDir = Join-Path $runDir 'profile'
$profileKey = 'UNCADTest' + $runId
$trustedDir = Join-Path $runDir 'bin'
$scriptPath = Join-Path $runDir 'run.scr'
$resultPath = Join-Path $runDir 'test.result'
$drawingPath = Join-Path $runDir 'input.dwg'
$consoleOutput = ''
$resultValue = ''
$succeeded = $false
# Never reuse an existing directory or trust a list of directories.
if ($trustedDir.Contains(';')) { throw "TEMP must resolve to one directory: $tempDir" }
New-Item -ItemType Directory -Path $runDir | Out-Null
try {
    New-Item -ItemType Directory -Path $profileDir, $trustedDir | Out-Null
    Copy-Item -LiteralPath $InputDrawing -Destination $drawingPath
    if ($PackageBundle) {
        Get-ChildItem -LiteralPath $PackageBundle | Copy-Item -Destination $trustedDir -Recurse
        Copy-Item -LiteralPath $assembly -Destination $trustedDir
        $hash = (Get-FileHash -LiteralPath (Join-Path $PackageBundle 'UNCAD.dll') -Algorithm SHA256).Hash
        if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $trustedDir 'UNCAD.dll') -Algorithm SHA256).Hash) {
            throw 'Packaged plugin does not match its isolated copy.'
        }
    } else {
        Get-ChildItem -LiteralPath (Split-Path -LiteralPath $assembly) |
            Copy-Item -Destination $trustedDir -Recurse -Force
    }

    # Check the actual profile before granting trust. Only the isolated copy of
    # the fixture is trusted, and only during NETLOAD. With no isolation the
    # command cannot run or produce PASS. Paths stay out of the ASCII script.
    $commands = @(
        '(setq uc_isolated (= (strcase (getvar "ROAMABLEROOTPREFIX")) (strcase (getenv "UNCAD_CAD_ROAMING"))))',
        '(if uc_isolated (progn (setq uc_trust (getvar "TRUSTEDPATHS")) (setvar "TRUSTEDPATHS" (getenv "UNCAD_CAD_BIN"))))',
        '(if uc_isolated (command "_.NETLOAD" (getenv "UNCAD_CAD_MODULE")))',
        '(if uc_isolated (setvar "TRUSTEDPATHS" uc_trust))',
        '(if uc_isolated (command (getenv "UNCAD_CAD_COMMAND")) (princ "CAD isolation failed"))',
        '_.QUIT',
        '_Y'
    )
    Set-Content -LiteralPath $scriptPath -Value $commands -Encoding ASCII

    # Redirect both streams without changing stdin or the caller's environment.
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = (Resolve-Path -LiteralPath $console).ProviderPath
    $start.WorkingDirectory = $PWD.ProviderPath
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::Unicode
    $start.Arguments = '/isolate "{0}" "{1}" /i "{2}" /s "{3}"' -f $profileKey, $profileDir, $drawingPath, $scriptPath
    $start.EnvironmentVariables['UNCAD_CAD_ROAMING'] = $profileDir + '\Roaming\'
    $start.EnvironmentVariables['UNCAD_CAD_BIN'] = $trustedDir
    $start.EnvironmentVariables['UNCAD_CAD_MODULE'] = Join-Path $trustedDir 'UNCAD.CadIntegration.dll'
    $start.EnvironmentVariables['UNCAD_CAD_COMMAND'] = $Command
    $start.EnvironmentVariables['UNCAD_CAD_INTEGRATION_RESULT'] = $resultPath
    if ($PackageBundle) {
        $start.EnvironmentVariables['UNCAD_CAD_PACKAGE_HASH'] = $hash
        $start.EnvironmentVariables['UNCAD_BENCHMARK_BOQ_TEMPLATE'] = Join-Path $trustedDir 'BOQ_Template.xlsx'
        foreach ($key in $ReportPaths.Keys) {
            if ($key -cnotmatch '^UNCAD_[A-Z0-9_]+_REPORT$') { throw "Unexpected report key: $key" }
            $start.EnvironmentVariables[$key] = $ReportPaths[$key]
        }
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $consoleExitCode = $process.ExitCode
        $global:LASTEXITCODE = $consoleExitCode
        $consoleOutput = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
    } finally {
        $process.Dispose()
    }
    if (Test-Path -LiteralPath $resultPath -PathType Leaf) {
        $resultValue = [IO.File]::ReadAllText($resultPath).Trim()
    }
    # A fixture can write PASS before a native crash during shutdown.
    if ($consoleExitCode -ne 0) {
        throw "AutoCAD integration test $Command exited with code $consoleExitCode.`n$resultValue`n$consoleOutput"
    }
    if ($resultValue -ne 'PASS') {
        throw "AutoCAD integration test $Command did not report PASS (exit code $consoleExitCode).`n$resultValue`n$consoleOutput"
    }
    $succeeded = $true
    Write-Host 'UNCAD AutoCAD integration: PASS'
}
finally {
    # Preserve native diagnostics on failure before discarding the profile.
    if (!$succeeded) {
        try {
            $keepDir = Join-Path $repoRoot 'tmp'
            New-Item -ItemType Directory -Path $keepDir -Force | Out-Null
            $keep = Join-Path $keepDir ($Command + '-' + $runId + '.cadlog.txt')
            [IO.File]::WriteAllText($keep, $consoleOutput, [Text.Encoding]::Unicode)
            Write-Host ('CAD 自检失败现场已保留：' + $keep)
            Write-Host ('结果文件内容：[' + $resultValue + ']')
        } catch { }
    }
    $ownedDir = Get-Item -LiteralPath $runDir -Force -ErrorAction SilentlyContinue
    if ($ownedDir -and $ownedDir.FullName -eq (Join-Path $tempDir "uncad-cad-$runId") -and
        !($ownedDir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $ownedDir.FullName -Recurse -Force -ErrorAction Continue
    }
}
