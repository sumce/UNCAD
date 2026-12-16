param(
    [string]$AutoCADDir = 'D:\Program Files\Autodesk\AutoCAD 2022',
    [ValidateRange(1, 20)][int]$Repeats = 3,
    [string]$RawDir = 'tmp\benchmarks',
    [string]$ReportMarkdown = '',
    [ValidateRange(1, 30000)][int[]]$XLayoutFrames = @(100, 1000, 5000, 10000),
    [switch]$SkipPureTests,
    [switch]$SkipU1DwgPdf,
    [switch]$SkipLargeXLayout
)
# UNCAD 性能基准采集（Issue #37 / #45，非发布门禁）。
# 可重复地运行：纯 Core xUnit 性能基线（PerformanceBaselineTests）、
# UNCAD_BENCHMARK_SELFTEST（U1F/U1U/U1S/XSTS/XLAYOUT 阶段计时）、既有
# PERF_SMOKE / PERFORMANCE_SELFTEST 真机自检、XLAYOUT 100..10000 框专项
# 计时与行为自检、U1DWG/U1PDF 自检墙钟时间；把原始报告与一份 markdown
# 汇总写入 -RawDir，可选 -ReportMarkdown 指定提交进 docs/ 的报告路径。
# 说明：PERF_SMOKE 仍是唯一性能门禁；本脚本只采集基线，不设阻断预算。
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runScript = Join-Path $repoRoot 'tests\UNCAD.CadIntegration\run.ps1'
if (!(Test-Path -LiteralPath $runScript)) { throw "run.ps1 not found: $runScript" }
# 所有自检都用模板图纸作底图（客户图纸 UNCAD.dwg 不在仓库里；各夹具自带合成对象）。
$templateDrawing = Join-Path $repoRoot 'src\UNCAD\bin\Release\net48\Resources\XFrameTemplate.dwg'
if (!(Test-Path -LiteralPath (Join-Path $repoRoot 'BOQ_Template.xlsx'))) {
    throw 'BOQ_Template.xlsx not found at repository root.'
}
$rawRoot = $RawDir
if (![System.IO.Path]::IsPathRooted($rawRoot)) { $rawRoot = Join-Path $repoRoot $rawRoot }
$stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$runDir = Join-Path $rawRoot $stamp
New-Item -ItemType Directory -Path $runDir -Force | Out-Null
$XLayoutFrames = @($XLayoutFrames | Where-Object { !$SkipLargeXLayout -or $_ -le 1000 } | Select-Object -Unique)
if (!$XLayoutFrames.Count) { throw 'No XLAYOUT frame sizes selected.' }
if (!(Test-Path -LiteralPath (Join-Path $AutoCADDir 'accoreconsole.exe'))) {
    throw 'AutoCAD 2022 Core Console is required. The benchmark was not run.'
}

$now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$gitCommit = (& git -C $repoRoot rev-parse --short HEAD 2>$null)
if (& git -C $repoRoot status --porcelain --untracked-files=normal) { $gitCommit += ' (working tree modified)' }
$gitBranch = (& git -C $repoRoot rev-parse --abbrev-ref HEAD 2>$null)
$osInfo = Get-CimInstance Win32_OperatingSystem
$cpuInfo = Get-CimInstance Win32_Processor | Select-Object -First 1
$ramGb = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
$dotnetVersion = (& dotnet --version 2>$null)
$accoreConsole = Join-Path $AutoCADDir 'accoreconsole.exe'
$autoCadVersion = ''
if (Test-Path -LiteralPath $accoreConsole) {
    $autoCadVersion = (Get-Item -LiteralPath $accoreConsole).VersionInfo.FileVersion
}
$uncadDll = Join-Path $repoRoot 'src\UNCAD\bin\Release\net48\UNCAD.dll'
Write-Host "=== UNCAD benchmark $stamp ==="
Write-Host "repo=$repoRoot commit=$gitCommit branch=$gitBranch"
Write-Host "raw=$runDir"

function Invoke-CadSelfTest {
    param(
        [string]$Command,
        [hashtable]$Environment = @{},
        [string]$LogName = $Command
    )
    $saved = @{}
    foreach ($key in $Environment.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, [string]$Environment[$key])
    }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $runScript `
            -Command $Command -AutoCADDir $AutoCADDir `
            -InputDrawing $templateDrawing 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousEap
        foreach ($key in $Environment.Keys) {
            [Environment]::SetEnvironmentVariable($key, $saved[$key])
        }
    }
    $watch.Stop()
    $logPath = Join-Path $runDir ($LogName + '.log')
    [System.IO.File]::WriteAllText($logPath, $output, (New-Object System.Text.UTF8Encoding($false)))
    if ($exitCode -eq 0) {
        foreach ($key in $Environment.Keys) {
            if ($key -like '*_REPORT' -and
                (!(Test-Path -LiteralPath $Environment[$key] -PathType Leaf) -or
                 (Get-Item -LiteralPath $Environment[$key]).Length -eq 0)) {
                Write-Warning "Missing evidence for $Command ($key)"
                $exitCode = 1
            }
        }
    }
    Write-Host ("  [{0}] exit={1} wall={2:n1}s" -f $LogName, $exitCode, $watch.Elapsed.TotalSeconds)
    return @{ ExitCode = $exitCode; Seconds = [math]::Round($watch.Elapsed.TotalSeconds, 1);
        Output = $output; Log = $logPath }
}

function Read-JsonFile {
    param([string]$Path)
    if (!(Test-Path -LiteralPath $Path)) { return $null }
    return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Test-MeasurementEvidence {
    param($Json, [string[]]$Stages, [int]$WarmCount, [bool]$ColdWriteOnly = $false)
    foreach ($name in $Stages) {
        $rows = @($Json.measurements | Where-Object { $_.name -eq $name })
        $expected = $WarmCount
        if ($ColdWriteOnly -and $name -eq 'xlayout.write_commit') { $expected = 0 }
        if ($rows.Count -ne 1 -or $null -eq $rows[0].coldMs -or
            $rows[0].samplesMs.Count -ne $expected -or $rows[0].repeats -ne $expected) {
            Write-Warning "Missing or incomplete benchmark stage $name"
            return $false
        }
    }
    return $true
}

function Format-Counts {
    param($Counts)
    if ($null -eq $Counts) { return '' }
    $parts = @()
    foreach ($property in $Counts.PSObject.Properties) {
        $parts += ('{0}={1}' -f $property.Name, $property.Value)
    }
    return ($parts -join ', ')
}

function Format-Number {
    param($Value, [string]$Format = '0.0')
    if ($null -eq $Value) { return '—' }
    return ([double]$Value).ToString($Format)
}

# ---------------------------------------------------------------- 1) pure core
$pureResult = $null
if (!$SkipPureTests) {
    Write-Host '[pure] PerformanceBaselineTests ...'
    $pureLog = Join-Path $runDir 'pure-performance-baseline.log'
    $pureTrx = Join-Path $runDir 'pure.trx'
    $pureWatch = [Diagnostics.Stopwatch]::StartNew()
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $pureOutput = & dotnet test (Join-Path $repoRoot 'tests\UNCAD.Tests\UNCAD.Tests.csproj') `
            -c Release --filter 'FullyQualifiedName~PerformanceBaselineTests' --nologo `
            --logger 'console;verbosity=detailed' --logger 'trx;LogFileName=pure.trx' `
            --results-directory $runDir 2>&1 | Out-String
        $pureExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousEap
    }
    $pureWatch.Stop()
    if ($pureExit -eq 0) {
        try {
            . (Join-Path $PSScriptRoot 'ci-trx-gate.ps1')
            $source = Join-Path $repoRoot 'tests\UNCAD.Tests\PerformanceBaselineTests.cs'
            $count = @(Select-String -LiteralPath $source -Pattern '^\s*\[Fact\]').Count
            [xml]$trx = Get-Content -LiteralPath $pureTrx -Raw
            Assert-CiTrxPassed -Trx $trx -ExpectedCount $count
        }
        catch {
            $pureExit = 1
            Write-Warning $_.Exception.Message
        }
    }
    [System.IO.File]::WriteAllText($pureLog, $pureOutput,
        (New-Object System.Text.UTF8Encoding($false)))
    $pureResult = @{ ExitCode = $pureExit;
        Seconds = [math]::Round($pureWatch.Elapsed.TotalSeconds, 1);
        Output = $pureOutput; Log = $pureLog }
    Write-Host ("  [pure] exit={0} wall={1:n1}s" -f $pureExit, $pureWatch.Elapsed.TotalSeconds)
}

# ------------------------------------------------- 2) UNCAD_BENCHMARK_SELFTEST
$benchmarkReport = Join-Path $runDir 'benchmark.json'
$benchmarkResult = Invoke-CadSelfTest -Command 'UNCAD_BENCHMARK_SELFTEST' -Environment @{
    UNCAD_BENCHMARK_FRAMES = '36'
    UNCAD_BENCHMARK_TEXTS = '35'
    UNCAD_BENCHMARK_LINES = '3600'
    UNCAD_BENCHMARK_CIRCUITS = '100'
    UNCAD_BENCHMARK_REPEATS = [string]$Repeats
    UNCAD_BENCHMARK_BOQ_TEMPLATE = (Join-Path $repoRoot 'BOQ_Template.xlsx')
    UNCAD_BENCHMARK_REPORT = $benchmarkReport
}
$benchmarkJson = Read-JsonFile -Path $benchmarkReport
$stages = @('u1u.scan', 'u1u.split_statistics', 'u1f.plan', 'u1s.boq_write', 'xsts.build', 'xlayout.arrange')
if (!(Test-MeasurementEvidence $benchmarkJson $stages $Repeats)) { $benchmarkResult.ExitCode = 1 }

# ------------------------------------------------------------ 3) PERF_SMOKE
$perfSmokeReport = Join-Path $runDir 'perf-smoke-report.txt'
$perfSmokeResult = Invoke-CadSelfTest -Command 'UNCAD_PERF_SMOKE' -Environment @{
    UNCAD_PERF_SMOKE_REPORT = $perfSmokeReport
}
$perfSmokeLines = @()
if (Test-Path -LiteralPath $perfSmokeReport) {
    $perfSmokeLines = @(Get-Content -LiteralPath $perfSmokeReport -Encoding UTF8 |
        Where-Object { $_ -match '冷启动|热态|合计|预算|结论|VERDICT|图框:|随机 Line|统计文字' })
}

# ------------------------------------------------ 4) UNCAD_PERFORMANCE_SELFTEST
$performanceReport = Join-Path $runDir 'performance-selftest-report.txt'
$performanceResult = Invoke-CadSelfTest -Command 'UNCAD_PERFORMANCE_SELFTEST' -Environment @{
    UNCAD_CAD_PERFORMANCE_REPORT = $performanceReport
}
$performanceLines = @()
if (Test-Path -LiteralPath $performanceReport) {
    $performanceLines = @(Get-Content -LiteralPath $performanceReport -Encoding UTF8)
}

# -------------------------------------------------- 5) XLAYOUT 100..10000 框
$xlayoutResults = @()
foreach ($frames in $XLayoutFrames) {
    $machines = [Math]::Min($frames, 10)
    $writeMode = '1'
    $filter = 'C00*'
    $repeat = $Repeats
    if ($frames -gt 100) { $machines = 50 }
    if ($frames -gt 1000) {
        $machines = 100
        $writeMode = '2'          # 仅冷启动写入，控制大图框耗时
        $filter = 'C0001'         # 精确词；通配词在 100/1000 上单独量化
        $repeat = [Math]::Min($Repeats, 2)
    }
    $xlayoutReport = Join-Path $runDir ("xlayout-$frames.json")
    $xlayoutRun = Invoke-CadSelfTest -Command 'UNCAD_XLAYOUT_BENCHMARK' -LogName "xlayout-$frames" -Environment @{
        UNCAD_XLAYOUT_BENCHMARK_FRAMES = [string]$frames
        UNCAD_XLAYOUT_BENCHMARK_MACHINES = [string]$machines
        UNCAD_XLAYOUT_BENCHMARK_REPEATS = [string]$repeat
        UNCAD_XLAYOUT_BENCHMARK_WRITE = $writeMode
        UNCAD_XLAYOUT_BENCHMARK_FILTER = $filter
        UNCAD_XLAYOUT_BENCHMARK_REPORT = $xlayoutReport
    }
    $xlayoutJson = Read-JsonFile -Path $xlayoutReport
    $xlStages = @('xlayout.scan', 'xlayout.identity', 'xlayout.pair', 'xlayout.filter', 'xlayout.arrange', 'xlayout.write_commit')
    if (!(Test-MeasurementEvidence $xlayoutJson $xlStages $repeat ($writeMode -eq '2')) -or
        $xlayoutJson.fixture.frames -ne $frames -or $xlayoutJson.fixture.machines -ne $machines) {
        $xlayoutRun.ExitCode = 1
    }
    $xlayoutResults += @{ Frames = $frames; ExitCode = $xlayoutRun.ExitCode;
        Seconds = $xlayoutRun.Seconds; WriteMode = $writeMode; Filter = $filter;
        Repeats = $repeat; Json = $xlayoutJson }
}

# ------------------------------------------------- 6) XLAYOUT 行为自检 + 探针
$xlayoutSelfReport = Join-Path $runDir 'xlayout-selftest.txt'
$xlayoutSelfResult = Invoke-CadSelfTest -Command 'UNCAD_XLAYOUT_GEOMETRY_SELFTEST' -Environment @{
    UNCAD_XLAYOUT_SELFTEST_REPORT = $xlayoutSelfReport
    UNCAD_XLAYOUT_PROBE = '0'
}
$xlayoutSelfLines = @()
if (Test-Path -LiteralPath $xlayoutSelfReport) {
    $xlayoutSelfLines = @(Get-Content -LiteralPath $xlayoutSelfReport -Encoding UTF8)
}
$xlayoutProbeReport = Join-Path $runDir 'xlayout-probe.txt'
$xlayoutProbeResult = Invoke-CadSelfTest -Command 'UNCAD_XLAYOUT_GEOMETRY_SELFTEST' -LogName 'xlayout-probe' -Environment @{
    UNCAD_XLAYOUT_SELFTEST_REPORT = $xlayoutProbeReport
    UNCAD_XLAYOUT_PROBE = '1'
}
$xlayoutProbeLines = @()
if (Test-Path -LiteralPath $xlayoutProbeReport) {
    $xlayoutProbeLines = @(Get-Content -LiteralPath $xlayoutProbeReport -Encoding UTF8 |
        Where-Object { $_ -match '^XL-' })
}

# ---------------------------------------------------------- 7) U1DWG / U1PDF 真机
$u1dwgResult = $null
$u1pdfResult = $null
if (!$SkipU1DwgPdf) {
    $u1dwgResult = Invoke-CadSelfTest -Command 'UNCAD_U1DWG_SELFTEST'
    $u1pdfResult = Invoke-CadSelfTest -Command 'UNCAD_U1PDF_SELFTEST'
}

$uncadVersion = if (Test-Path -LiteralPath $uncadDll) {
    (Get-Item -LiteralPath $uncadDll).VersionInfo.FileVersion
} else { '—' }
$scale = $XLayoutFrames -join ' / '
# ------------------------------------------------------------- markdown report
$sb = New-Object System.Text.StringBuilder
function Add-Line {
    param([string]$Text = '')
    [void]$sb.AppendLine($Text)
}
Add-Line '# UNCAD 性能基线报告（Issues #37 / #45）'
Add-Line ''
Add-Line ('生成时间（UTC）：{0}；基线提交：`{1}`（分支 `{2}`）。' -f $now, $gitCommit, $gitBranch)
Add-Line ''
Add-Line '本报告由 `scripts/benchmark.ps1` 采集。**PERF_SMOKE 仍是唯一性能门禁**；本报告只建立非阻断基线，不设阻断预算。原始 JSON/日志在 `tmp/benchmarks/<时间戳>/`（未提交）。'
Add-Line ''
Add-Line '## 1. 环境'
Add-Line ''
Add-Line '| 项 | 值 |'
Add-Line '| --- | --- |'
Add-Line ('| OS | {0} {1} |' -f $osInfo.Caption, $osInfo.Version)
Add-Line ('| CPU | {0}（{1} 核 / {2} 逻辑处理器） |' -f $cpuInfo.Name.Trim(), $cpuInfo.NumberOfCores, $cpuInfo.NumberOfLogicalProcessors)
Add-Line ('| 内存 | {0} GB |' -f $ramGb)
Add-Line ('| AutoCAD Core Console | {0} |' -f $autoCadVersion)
Add-Line ('| .NET SDK | {0} |' -f $dotnetVersion)
Add-Line ('| UNCAD.dll FileVersion（Release 构建） | {0} |' -f $uncadVersion)
Add-Line ('| 采样重复次数（默认） | {0} |' -f $Repeats)
Add-Line ''
Add-Line '## 2. 覆盖与口径'
Add-Line ''
Add-Line '| 范围 | 采集方式 | 说明 |'
Add-Line '| --- | --- | --- |'
Add-Line '| U1F/U1U 扫描与统计 | `UNCAD_BENCHMARK_SELFTEST`：36 框，每框 35 条统计文字，另有 3600 条随机线 | 整图 `FrameRegionCollector.Collect` + 按框 `Split`/`FillStatisticsModule.Execute`（与批量 U1U preflight 同链） |'
Add-Line '| U1F/U1U 身份读取 | 既有 `UNCAD_PERFORMANCE_SELFTEST`（1000 框组） | `Split` 与 `FrameIdentityReader.Read` 各 1000 次；墙钟为整个自检（含夹具生成） |'
Add-Line '| U1F/U1U 规划 | `UNCAD_BENCHMARK_SELFTEST`：`TableFillPlanner.Build` + `FillReviewData.Create` × 100 回路 | 纯 Core；未含 UI 审阅 |'
Add-Line '| U1S 导出路径 | `UNCAD_BENCHMARK_SELFTEST`：`BoqWorkbookWriter.Write`（真实 `BOQ_Template.xlsx`，含 DATA 表）× 100 回路 | 纯 BOQ+DATA 写盘/更新；未含读取图框/整机门禁/UI |'
Add-Line '| XSTS | `UNCAD_BENCHMARK_SELFTEST`：`XstsReportBuilder.Build` 1000 机台 × 20 回路；另有纯 Core xUnit 基线 | 1000×20 为纯 Core 合成输入 |'
Add-Line '| XLAYOUT | `UNCAD_XLAYOUT_BENCHMARK`：本次规模见第 7 节；`UNCAD_XLAYOUT_GEOMETRY_SELFTEST` | scan/identity/pair/filter/arrange 为真实 CAD + Core；write_commit 为按 placement 平移图框及框内实体并提交（完整 Feature 写路径含 UI/标签/黄框，Core Console 无头不可驱动） |'
Add-Line '| U1DWG / U1PDF | 既有 `UNCAD_U1DWG_SELFTEST` / `UNCAD_U1PDF_SELFTEST` | 记录自检墙钟；各自包含夹具与导出/出图，非隔离阶段耗时 |'
Add-Line '| 未测量 | — | 交互式 UI/审阅/弹窗等待；WebView2/WPF 3D 预览；网络路径；U1PDF 大规模批量；XLAYOUT 10000 框通配词过滤（见 §7）；长任务资源泄漏（仅单进程内重复采样） |'
Add-Line ''
Add-Line '## 3. 命令执行结果'
Add-Line ''
Add-Line '退出码包含报告完整性校验。缺少必需的阶段、重复样本或报告时记录为失败。'
Add-Line ''
Add-Line '| 命令 | 退出码 | 墙钟(s) |'
Add-Line '| --- | ---: | ---: |'
if ($pureResult) {
    Add-Line ('| `dotnet test --filter PerformanceBaselineTests` | {0} | {1} |' -f $pureResult.ExitCode, (Format-Number $pureResult.Seconds '0.0'))
}
Add-Line ('| `UNCAD_BENCHMARK_SELFTEST` | {0} | {1} |' -f $benchmarkResult.ExitCode, (Format-Number $benchmarkResult.Seconds '0.0'))
Add-Line ('| `UNCAD_PERF_SMOKE` | {0} | {1} |' -f $perfSmokeResult.ExitCode, (Format-Number $perfSmokeResult.Seconds '0.0'))
Add-Line ('| `UNCAD_PERFORMANCE_SELFTEST` | {0} | {1} |' -f $performanceResult.ExitCode, (Format-Number $performanceResult.Seconds '0.0'))
foreach ($entry in $xlayoutResults) {
    Add-Line ('| `UNCAD_XLAYOUT_BENCHMARK` {0} 框 | {1} | {2} |' -f $entry.Frames, $entry.ExitCode, (Format-Number $entry.Seconds '0.0'))
}
Add-Line ('| `UNCAD_XLAYOUT_GEOMETRY_SELFTEST`（判定） | {0} | {1} |' -f $xlayoutSelfResult.ExitCode, (Format-Number $xlayoutSelfResult.Seconds '0.0'))
Add-Line ('| `UNCAD_XLAYOUT_GEOMETRY_SELFTEST`（探针观察） | {0} | {1} |' -f $xlayoutProbeResult.ExitCode, (Format-Number $xlayoutProbeResult.Seconds '0.0'))
if ($u1dwgResult) { Add-Line ('| `UNCAD_U1DWG_SELFTEST` | {0} | {1} |' -f $u1dwgResult.ExitCode, (Format-Number $u1dwgResult.Seconds '0.0')) }
if ($u1pdfResult) { Add-Line ('| `UNCAD_U1PDF_SELFTEST` | {0} | {1} |' -f $u1pdfResult.ExitCode, (Format-Number $u1pdfResult.Seconds '0.0')) }
Add-Line ''
Add-Line '## 4. 纯 Core xUnit 基线（`PerformanceBaselineTests`）'
Add-Line ''
Add-Line '```text'
if ($pureResult) {
    $perfLines = @($pureResult.Output -split "`r?`n" | Where-Object { $_ -match '\[PERF\]' })
    if ($perfLines.Count -eq 0) { Add-Line '(未解析到 [PERF] 行；见日志)' }
    foreach ($line in $perfLines) { Add-Line $line.Trim() }
} else { Add-Line '本次指定了 -SkipPureTests，未执行。' }
Add-Line '```'
Add-Line ''
Add-Line '## 5. 阶段基准（`UNCAD_BENCHMARK_SELFTEST`，36 框 / 3600 线 / 100 回路）'
Add-Line ''
Add-Line '| 阶段 | 类别 | 冷启动(ms) | 中位数(ms) | p95(ms) | 样本(ms) | 峰值工作集(MB) | 计数 |'
Add-Line '| --- | --- | ---: | ---: | ---: | --- | ---: | --- |'
if ($benchmarkJson -and $benchmarkResult.ExitCode -eq 0) {
    foreach ($measurement in $benchmarkJson.measurements) {
        Add-Line ('| `{0}` | {1} | {2} | {3} | {4} | {5} | {6} | {7} |' -f
            $measurement.name, $measurement.category,
            (Format-Number $measurement.coldMs), (Format-Number $measurement.medianMs),
            (Format-Number $measurement.p95Ms),
            (($measurement.samplesMs | ForEach-Object { (Format-Number $_) }) -join ', '),
            (Format-Number $measurement.peakWorkingSetMB),
            (Format-Counts $measurement.counts))
    }
    Add-Line ''
    Add-Line ('夹具生成 {0} ms（不计入阶段耗时）；帧来源 `{1}`。峰值工作集为 accoreconsole 进程累计峰值；托管内存见原始 JSON。' -f
        (Format-Number $benchmarkJson.fixture.fixtureBuildMs),
        $benchmarkJson.fixture.frameSource)
}
Add-Line ''
Add-Line '## 6. 既有真机自检基线'
Add-Line ''
Add-Line '### 6.1 `UNCAD_PERF_SMOKE`（发布门禁，36 框 + 3600 线，默认预算 30s）'
Add-Line ''
Add-Line '```text'
foreach ($line in $perfSmokeLines) { Add-Line $line.Trim() }
Add-Line '```'
Add-Line ''
Add-Line '### 6.2 `UNCAD_PERFORMANCE_SELFTEST`（1000 框组；Split / 身份读取 / XSTS / 连通标签扫描）'
Add-Line ''
Add-Line '```text'
foreach ($line in $performanceLines) { Add-Line $line.Trim() }
Add-Line '```'
Add-Line ''
Add-Line '### 6.3 `UNCAD_U1DWG_SELFTEST` / `UNCAD_U1PDF_SELFTEST`（自检墙钟）'
Add-Line ''
Add-Line '| 自检 | 退出码 | 墙钟(s) | 备注 |'
Add-Line '| --- | ---: | ---: | --- |'
if ($u1dwgResult) { Add-Line ('| `UNCAD_U1DWG_SELFTEST` | {0} | {1} | 含夹具、DWG 导出与校验 |' -f $u1dwgResult.ExitCode, (Format-Number $u1dwgResult.Seconds '0.0')) }
if ($u1pdfResult) { Add-Line ('| `UNCAD_U1PDF_SELFTEST` | {0} | {1} | 含夹具、PDF 出图与内容/页数校验 |' -f $u1pdfResult.ExitCode, (Format-Number $u1pdfResult.Seconds '0.0')) }
if (!$u1dwgResult) { Add-Line '| `UNCAD_U1DWG_SELFTEST` | — | — | 本次以 `-SkipU1DwgPdf` 跳过 |' }
if (!$u1pdfResult) { Add-Line '| `UNCAD_U1PDF_SELFTEST` | — | — | 本次以 `-SkipU1DwgPdf` 跳过 |' }
Add-Line ''
Add-Line ('## 7. XLAYOUT 专项（{0} 框）' -f $scale)
Add-Line ''
Add-Line '阶段口径：scan=`FrameRegionCollector.CollectForLayout`；identity=`FrameIdentityReader.ReadLayoutIdentity` 逐框；pair=`CircuitMatcher.Pair` 逐机台（纯 Core）；filter=`XLayoutSelectionFilter.MatchesCircuit` 逐项（纯 Core，带已知机台集合）；arrange=`XLayoutLayout.Arrange`（纯 Core）；write_commit=按 placement 平移图框框内实体 + 事务提交（1000 框及以下取冷启动 + 重复；5000/10000 框仅冷启动）。'
Add-Line ''
Add-Line '| 框数 | 机台 | scan 冷/中位(ms) | identity 冷/中位(ms) | pair 中位(ms) | filter 词 / 中位(ms) | arrange 中位(ms) | write_commit 冷/中位(ms) | 峰值工作集(MB) |'
Add-Line '| ---: | ---: | ---: | ---: | ---: | --- | ---: | ---: | ---: |'
foreach ($entry in $xlayoutResults) {
    $json = $entry.Json
    if ($null -eq $json -or $entry.ExitCode -ne 0) {
        Add-Line ('| {0} | — | 失败（exit {1}，见日志） | | | | | | |' -f $entry.Frames, $entry.ExitCode)
        continue
    }
    $byName = @{}
    foreach ($measurement in $json.measurements) { $byName[$measurement.name] = $measurement }
    $scan = $byName['xlayout.scan']
    $identity = $byName['xlayout.identity']
    $pair = $byName['xlayout.pair']
    $filter = $byName['xlayout.filter']
    $arrange = $byName['xlayout.arrange']
    $write = $byName['xlayout.write_commit']
    $peak = 0
    foreach ($measurement in $json.measurements) {
        if ([double]$measurement.peakWorkingSetMB -gt $peak) { $peak = [double]$measurement.peakWorkingSetMB }
    }
    $writeText = '未测'
    if ($write) {
        $writeText = '{0} / {1}' -f (Format-Number $write.coldMs), (Format-Number $write.medianMs)
    }
    Add-Line ('| {0} | {1} | {2} / {3} | {4} / {5} | {6} | `{7}` / {8} | {9} | {10} | {11} |' -f
        $entry.Frames, $json.fixture.machines,
        (Format-Number $scan.coldMs), (Format-Number $scan.medianMs),
        (Format-Number $identity.coldMs), (Format-Number $identity.medianMs),
        (Format-Number $pair.medianMs),
        $filter.counts.terms, (Format-Number $filter.medianMs),
        (Format-Number $arrange.medianMs),
        $writeText, (Format-Number $peak))
}
Add-Line ''
Add-Line '阶段耗时取自本次测量。通配词和精确词使用不同输入，不能直接按图框数外推。写入阶段只计一次正向平移和事务提交，样本间的反向复位在计时之外。'
Add-Line ''
Add-Line '### 7.1 `UNCAD_XLAYOUT_GEOMETRY_SELFTEST` 行为断言'
Add-Line ''
Add-Line ('退出码 {0}。断言/观察行：' -f $xlayoutSelfResult.ExitCode)
Add-Line ''
Add-Line '```text'
foreach ($line in ($xlayoutSelfLines | Where-Object { $_ -match '^(PASS|FAIL|观察|=== 结果)' })) { Add-Line $line.Trim() }
Add-Line '```'
Add-Line ''
Add-Line '### 7.2 共享采集器与直接平移的对照探针'
Add-Line ''
Add-Line '```text'
foreach ($line in $xlayoutProbeLines) { Add-Line $line.Trim() }
Add-Line '```'
Add-Line ''
Add-Line '探针只观察、不判定；`UNCAD_XLAYOUT_GEOMETRY_SELFTEST` 的断言覆盖扫描/身份/同名配对/选中写入/未选对象与句柄集合/颜色/10 次幂等/事务回滚/锁定层失败回滚与解锁重试。探针不经过碰撞预检，安全移动链和托管图元需另跑 #55 的 UNCAD_XLAYOUT_SELFTEST。'
Add-Line ''
Add-Line '## 8. 未测量与限制'
Add-Line ''
Add-Line '- 中位数仅统计热样本，样本不足 20 个时不报告 p95。超过 1000 框时最多取 2 个热样本，写入只测首次。'
Add-Line '- 每次 CAD 命令单独启动 accoreconsole，阶段内重复使用同一进程。自检墙钟包含构建和进程启动；不含 UI 等待、WebView2/WPF 预览、许可网络校验、网络路径/UNC 台账、长时间运行内存泄漏。'
Add-Line '- U1DWG/U1PDF 只记录自检墙钟；未拆分“读图框/导出/绘图”阶段。'
Add-Line '- 未优化任何生产代码；`UNCAD_PERF_SMOKE` 门禁保持不变。'
Add-Line ('- 本地原始日志与 JSON 的运行编号为 `{0}`。' -f $stamp)
Add-Line ''

$markdown = $sb.ToString()
if ([string]::IsNullOrWhiteSpace($ReportMarkdown)) {
    $ReportMarkdown = Join-Path $runDir 'PERFORMANCE-BASELINE.md'
} elseif (![System.IO.Path]::IsPathRooted($ReportMarkdown)) {
    $ReportMarkdown = Join-Path $repoRoot $ReportMarkdown
}
[System.IO.File]::WriteAllText($ReportMarkdown, $markdown,
    (New-Object System.Text.UTF8Encoding($false)))
Write-Host ''
Write-Host "report=$ReportMarkdown"
Write-Host "raw logs=$runDir"
$failed = $false
foreach ($entry in @($benchmarkResult, $perfSmokeResult, $performanceResult,
        $xlayoutSelfResult, $xlayoutProbeResult, $u1dwgResult, $u1pdfResult)) {
    if ($entry -and $entry.ExitCode -ne 0) { $failed = $true }
}
foreach ($entry in $xlayoutResults) { if ($entry.ExitCode -ne 0) { $failed = $true } }
if ($pureResult -and $pureResult.ExitCode -ne 0) { $failed = $true }
if (!($xlayoutSelfLines -match '^=== 结果: PASS') -or !$xlayoutProbeLines) {
    Write-Warning 'Required benchmark evidence is missing.'
    $failed = $true
}
if ($failed) {
    Write-Host 'BENCHMARK: some commands failed; see table/logs.'
    exit 1
}
Write-Host 'BENCHMARK: all commands completed.'
