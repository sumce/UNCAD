# No Pester dependency: runs on Windows PowerShell in the hosted workflow.
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "ci-trx-gate.ps1")

function New-TestTrx([int]$Total, [int]$Executed, [int]$Passed, [int]$Failed, [int]$Skipped, [string]$Outcome) {
    $record = if ($Total -gt 0) { "<UnitTestResult testName='sample' outcome='$Outcome'/>" } else { "" }
    return [xml]("<TestRun xmlns='http://microsoft.com/schemas/VisualStudio/TeamTest/2010'><Results>$record</Results><ResultSummary><Counters total='$Total' executed='$Executed' passed='$Passed' failed='$Failed' notExecuted='$Skipped'/></ResultSummary></TestRun>")
}

function Assert-Rejected([xml]$Trx, [int]$Expected, [string]$Case) {
    $rejected = $false
    try { Assert-CiTrxPassed -Trx $Trx -ExpectedCount $Expected }
    catch { $rejected = $true }
    if (-not $rejected) { throw "Gate accepted invalid case: $Case" }
    Write-Host "Rejected as expected: $Case"
}

$valid = New-TestTrx 1 1 1 0 0 "Passed"
Assert-CiTrxPassed -Trx $valid -ExpectedCount 1
Assert-Rejected (New-TestTrx 0 0 0 0 0 "Passed") 1 "zero tests"
Assert-Rejected (New-TestTrx 1 0 0 0 1 "NotExecuted") 1 "skipped"
Assert-Rejected (New-TestTrx 1 1 0 1 0 "Failed") 1 "failure"
Assert-Rejected $valid 2 "partial execution"
Assert-Rejected $valid 0 "zero expected"
Assert-Rejected ([xml]"<TestRun/>") 1 "missing counters"
Assert-Rejected (New-TestTrx 1 1 1 0 0 "Failed") 1 "inconsistent result"
$missingRecord = [xml]($valid.OuterXml -replace "<UnitTestResult[^>]+/>", "")
Assert-Rejected $missingRecord 1 "missing result record"
Write-Host "TRX gate regression checks passed."
