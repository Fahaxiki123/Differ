#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WorkspaceRoot,
    [Parameter(Mandatory)][string]$LogDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$expected = @(Get-ChildItem -LiteralPath (Join-Path $WorkspaceRoot 'tests') -Directory | ForEach-Object {
    Get-ChildItem -LiteralPath $_.FullName -File -Filter '*Tests.csproj' | ForEach-Object { $_.BaseName }
})
$reports = @(Get-ChildItem -LiteralPath (Join-Path $LogDirectory 'test-results') -File -Filter '*.trx')
if ($expected.Count -eq 0 -or $reports.Count -ne $expected.Count) {
    throw "Expected one TRX per test project ($($expected.Count)); found $($reports.Count)."
}

$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$count = 0
foreach ($file in $reports) {
    [xml]$report = Get-Content -LiteralPath $file.FullName -Raw
    $assembly = [IO.Path]::GetFileNameWithoutExtension(@($report.TestRun.TestDefinitions.UnitTest)[0].storage)
    if ($assembly -notin $expected -or -not $seen.Add($assembly)) {
        throw "Unexpected or duplicate test assembly: $assembly"
    }
    $all = @($report.TestRun.Results.UnitTestResult)
    $counters = $report.TestRun.ResultSummary.Counters
    if ($all.Count -eq 0 -or $all.Count -ne [int]$counters.total -or $all.Count -ne [int]$counters.passed) {
        throw "Incomplete tests for $assembly in $($file.Name). Every test must run and pass."
    }
    foreach ($result in $all) {
        if ($result.outcome -ne 'Passed') { throw "Test $($result.testName) was $($result.outcome)." }
    }
    $count += $all.Count
}
return $count
