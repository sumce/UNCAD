# Shared hosted result gate. TRX is additional evidence, not a substitute for
# the source-count and process exit checks in ci-local.ps1.
function Assert-CiTrxPassed {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][xml]$Trx,
        [Parameter(Mandatory = $true)][int]$ExpectedCount
    )
    if ($ExpectedCount -le 0) { throw "Expected test count must be positive." }
    $counters = $Trx.SelectSingleNode("/*[local-name()='TestRun']/*[local-name()='ResultSummary']/*[local-name()='Counters']")
    if ($null -eq $counters) { throw "TRX has no ResultSummary/Counters." }
    foreach ($name in @("total", "executed", "passed", "failed", "notExecuted")) {
        $value = 0
        if (-not [int]::TryParse($counters.GetAttribute($name), [ref]$value)) {
            throw "TRX missing or invalid counter: $name"
        }
        $required = if ($name -in @("failed", "notExecuted")) { 0 } else { $ExpectedCount }
        if ($value -ne $required) { throw "TRX $name=$value; required $required." }
    }
    $results = $Trx.SelectNodes("/*[local-name()='TestRun']/*[local-name()='Results']/*[local-name()='UnitTestResult']")
    if ($results.Count -ne $ExpectedCount) {
        throw "TRX result records=$($results.Count); required $ExpectedCount."
    }
    foreach ($result in $results) {
        if ($result.GetAttribute("outcome") -ne "Passed") {
            throw "TRX contains a non-passing result: $($result.GetAttribute('testName'))."
        }
    }
    Write-Host "TRX verified: total=$ExpectedCount executed=$ExpectedCount passed=$ExpectedCount skipped=0."
}
