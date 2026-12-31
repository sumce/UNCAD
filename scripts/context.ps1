[CmdletBinding()]
param(
    [ValidateSet("All", "Fill", "QuickLine", "Layout", "Stats", "Search", "Work", "Settings", "Submit")]
    [string]$Area = "All",
    [switch]$IncludeTests,
    [string]$OutputFile = ""
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$commonFiles = @(
    "AGENTS.md",
    "docs\PROJECT_CONTEXT.md",
    "docs\DECISIONS.md",
    "docs\KNOWN-ISSUES.md",
    "docs\ENGINEERING-RULES.md",
    "docs\DEVELOPMENT.md"
)
$files = New-Object System.Collections.Generic.List[string]

function Add-RelativeFile {
    param([string]$RelativePath)
    $full = Join-Path $root $RelativePath
    if (Test-Path -LiteralPath $full -PathType Leaf) {
        if (-not $files.Contains($RelativePath)) { [void]$files.Add($RelativePath) }
    }
}

function Add-SourceDirectory {
    param([string]$RelativePath)
    $full = Join-Path $root $RelativePath
    if (Test-Path -LiteralPath $full -PathType Container) {
        Get-ChildItem -LiteralPath $full -Filter *.cs -File -Recurse |
            Sort-Object FullName |
            ForEach-Object {
                $relative = $_.FullName.Substring($root.Length).TrimStart('\', '/')
                Add-RelativeFile $relative
            }
    }
}

function Add-TestMatches {
    param([string[]]$Patterns)
    $testRoot = Join-Path $root "tests\UNCAD.Tests"
    foreach ($pattern in $Patterns) {
        Get-ChildItem -LiteralPath $testRoot -Filter $pattern -File -ErrorAction SilentlyContinue |
            Sort-Object Name |
            ForEach-Object {
                $relative = $_.FullName.Substring($root.Length).TrimStart('\', '/')
                Add-RelativeFile $relative
            }
    }
}

$commonFiles | ForEach-Object { Add-RelativeFile $_ }
Add-RelativeFile "src\UNCAD\Infra\CommandIds.cs"
Add-RelativeFile "src\UNCAD\Infra\CommandHelpCatalog.cs"

switch ($Area) {
    "All" {
        Add-SourceDirectory "src\UNCAD\Core"
        Add-SourceDirectory "src\UNCAD\Cad"
        Add-SourceDirectory "src\UNCAD\Features"
        Add-SourceDirectory "src\UNCAD\Infra"
        Add-SourceDirectory "src\UNCAD\UI"
    }
    "Fill" {
        Add-SourceDirectory "src\UNCAD\Features\Fill"
        Add-SourceDirectory "src\UNCAD\Core\Fill"
        Add-SourceDirectory "src\UNCAD\Core\Excel"
        Add-RelativeFile "src\UNCAD\Infra\ConfigKeys.cs"
        Add-RelativeFile "src\UNCAD\Infra\FillSettings.cs"
        Add-RelativeFile "src\UNCAD\Infra\FillColorSettings.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\FillReviewWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\FillReviewWindow.xaml.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\FillUpdateCompareWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\FillUpdateCompareWindow.xaml.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\BatchFillConfirmationWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\BatchFillConfirmationWindow.xaml.cs"
    }
    "QuickLine" {
        Add-SourceDirectory "src\UNCAD\Features\Unl"
        Add-SourceDirectory "src\UNCAD\Core\QuickLine"
        Add-SourceDirectory "src\UNCAD\Cad\QuickLine"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLine3dWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLine3dWindow.xaml.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLine3dBatchScene.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLine3dScene.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLine3dViewportControl.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLineOrbitPreviewControl.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\QuickLineOrbitSceneBuilder.cs"
        Add-RelativeFile "src\UNCAD\UI\UiTheme.cs"
    }
    "Layout" {
        Add-SourceDirectory "src\UNCAD\Features\XLayout"
        Add-SourceDirectory "src\UNCAD\Core\Dwg"
        Add-SourceDirectory "src\UNCAD\Core\Geometry"
        Add-RelativeFile "src\UNCAD\Cad\FrameRegionCollector.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XLayoutSummaryWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XLayoutSummaryWindow.xaml.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XmergeWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XmergeWindow.xaml.cs"
    }
    "Stats" {
        Add-SourceDirectory "src\UNCAD\Features\Stat"
        Add-SourceDirectory "src\UNCAD\Features\Unadd"
        Add-SourceDirectory "src\UNCAD\Core\Stat"
        Add-SourceDirectory "src\UNCAD\Core\Text"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XstsWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XstsWindow.xaml.cs"
    }
    "Search" {
        Add-SourceDirectory "src\UNCAD\Core\Search"
        Add-SourceDirectory "src\UNCAD\Cad\Search"
        Add-SourceDirectory "src\UNCAD\Features\Search"
        Add-RelativeFile "src\UNCAD\Features\Shared\ModelessWindowHost.cs"
        Add-RelativeFile "src\UNCAD\Features\Shared\DrawingWindowSession.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\DrawingWindowPlacement.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\SearchResultPreview.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XSearchWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XSearchWindow.xaml.cs"
    }
    "Work" {
        Add-SourceDirectory "src\UNCAD\Core\Work"
        Add-SourceDirectory "src\UNCAD\Features\Work"
        Add-SourceDirectory "src\UNCAD\Core\Trace"
        Add-RelativeFile "src\UNCAD\Core\Report\TraceExcelReporter.cs"
        Add-RelativeFile "src\UNCAD\Infra\ReviewSettings.cs"
        Add-RelativeFile "src\UNCAD\Features\Shared\WorkScope.cs"
        Add-RelativeFile "src\UNCAD\Features\Shared\ReadProgress.cs"
        Add-RelativeFile "src\UNCAD\Features\Fill\XTraceFeature.cs"
        Add-RelativeFile "src\UNCAD\Features\Fill\XTraceSession.cs"
        Add-RelativeFile "src\UNCAD\Features\Fill\TraceRead.cs"
        Add-RelativeFile "src\UNCAD\Features\Fill\TraceRoutes.cs"
        Add-RelativeFile "src\UNCAD\Cad\Frame\TraceTargets.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XTraceWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XTraceWindow.xaml.cs"
        Add-RelativeFile "src\UNCAD\Core\Fill\CircuitMatcher.cs"
        Add-RelativeFile "src\UNCAD\Core\Dwg\XLayoutMachineSummary.cs"
        Add-RelativeFile "src\UNCAD\Cad\Frame\WorkDrawing.cs"
        Add-RelativeFile "src\UNCAD\Cad\Frame\FrameIdentityReader.cs"
        Add-RelativeFile "src\UNCAD\Cad\Frame\FillSelectionCollector.cs"
        Add-RelativeFile "src\UNCAD\Cad\FrameRegionCollector.cs"
        Add-RelativeFile "src\UNCAD\Cad\SelectionService.cs"
        Add-RelativeFile "src\UNCAD\Cad\Search\DrawingSearchView.cs"
        Add-RelativeFile "src\UNCAD\Features\Shared\DrawingWindowSession.cs"
        Add-RelativeFile "src\UNCAD\Features\Shared\ModelessWindowHost.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\DrawingWindowPlacement.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XWorkWindow.xaml"
        Add-RelativeFile "src\UNCAD\UI\Wpf\XWorkWindow.xaml.cs"
    }
    "Settings" {
        Add-SourceDirectory "src\UNCAD\Features\ConfigCenter"
        Add-SourceDirectory "src\UNCAD\UI\Wpf\Settings"
        Add-RelativeFile "src\UNCAD\Infra\ConfigKeys.cs"
        Add-RelativeFile "src\UNCAD\Infra\FillSettings.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\SettingsWindow.xaml.cs"
        Add-RelativeFile "src\UNCAD\UI\Wpf\ConfigSharePreviewWindow.xaml.cs"
    }
    "Submit" {
        Add-SourceDirectory "src\UNCAD\Features\Submit"
        Add-SourceDirectory "src\UNCAD\Core\Submission"
        Add-SourceDirectory "src\UNCAD\Core\IO"
    }
}

if ($IncludeTests) {
    switch ($Area) {
        "All" { Add-TestMatches @("*Tests.cs") }
        "Fill" { Add-TestMatches @("*Fill*Tests.cs", "*Boq*Tests.cs", "*Excel*Tests.cs", "*Frame*Tests.cs", "*Outlet*Tests.cs") }
        "QuickLine" {
            Add-RelativeFile "tests\UNCAD.CadIntegration\LineEntrySelfTestCommand.cs"
                        Add-TestMatches @("*QuickLine*Tests.cs", "FillOrbitPreviewWindowTests.cs",
                "AuditRoundContractTests.cs", "BundleLoadingTests.cs")
        }
        "Layout" { Add-TestMatches @("*Layout*Tests.cs", "*Dwg*Tests.cs", "*Frame*Tests.cs") }
        "Stats" { Add-TestMatches @("*Stat*Tests.cs", "*Xsts*Tests.cs", "*Summation*Tests.cs") }
        "Search" {
            Add-TestMatches @("DrawingSearch*Tests.cs", "SearchListTests.cs", "XSearch*Tests.cs", "CommandRegistrationTests.cs")
            Add-RelativeFile "tests\UNCAD.CadIntegration\XSearchSelfTestCommand.cs"
        }
        "Work" {
            Add-TestMatches @("Work*Tests.cs", "XWork*Tests.cs", "Trace*Tests.cs", "XTrace*Tests.cs",
                "ReviewSettingsTests.cs", "CommandRegistrationTests.cs")
            Add-RelativeFile "tests\UNCAD.CadIntegration\TraceSelfTestCommand.cs"
            Add-RelativeFile "tests\UNCAD.CadIntegration\XWorkSelfTestCommand.cs"
        }
        "Settings" { Add-TestMatches @("*Config*Tests.cs", "*Settings*Tests.cs") }
        "Submit" { Add-TestMatches @("*Submission*Tests.cs", "*Submit*Tests.cs") }
    }
}

$branch = (& git -C $root branch --show-current 2>$null)
$status = @(& git -C $root status --short 2>$null)
$recent = @(& git -C $root log -5 --oneline 2>$null)
$lines = New-Object System.Collections.Generic.List[string]
[void]$lines.Add("# UNCAD context pack")
[void]$lines.Add("")
[void]$lines.Add("Area: $Area")
[void]$lines.Add("Branch: $branch")
[void]$lines.Add("Generated: $([DateTime]::Now.ToString('yyyy-MM-dd HH:mm:ss'))")
[void]$lines.Add("")
[void]$lines.Add("## Recent commits")
$recent | ForEach-Object { [void]$lines.Add("- $_") }
[void]$lines.Add("")
[void]$lines.Add("## Worktree")
if ($status.Count -eq 0) { [void]$lines.Add("- clean") }
else { $status | ForEach-Object { [void]$lines.Add("- ``$_``") } }
[void]$lines.Add("")
[void]$lines.Add("## Read these files")
$files | ForEach-Object { [void]$lines.Add("- ``$_``") }

$content = $lines -join [Environment]::NewLine
if ([string]::IsNullOrWhiteSpace($OutputFile)) {
    Write-Output $content
} else {
    $destination = if ([IO.Path]::IsPathRooted($OutputFile)) {
        $OutputFile
    } else {
        Join-Path $root $OutputFile
    }
    $parent = Split-Path -Parent $destination
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    Set-Content -LiteralPath $destination -Value $content -Encoding UTF8
    Write-Output "Context pack: $destination"
}
