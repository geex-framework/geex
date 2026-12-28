param([Parameter(Mandatory)][string] $ResultsDirectory)
$ErrorActionPreference = 'Stop'

$plan = Get-Content -LiteralPath "$ResultsDirectory/plan.json" -Raw | ConvertFrom-Json
$exitCode = (Get-Content -LiteralPath "$ResultsDirectory/execute.json" -Raw | ConvertFrom-Json).exitCode
[xml]$report = Get-Content -LiteralPath "$ResultsDirectory/run.trx" -Raw
$results = @($report.SelectNodes('/*[local-name()="TestRun"]/*[local-name()="Results"]/*[local-name()="UnitTestResult"]'))
$failed = @($results | Where-Object outcome -ne 'Passed')

# Repeated display names are legal. xUnit may also discover one MemberData method and run many rows.
$remaining = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
$expanded = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$extra = [Collections.Generic.List[string]]::new()
foreach ($name in $plan.tests) { $remaining[$name]++ }
foreach ($result in $results) {
    $name = $result.testName
    if ($remaining.ContainsKey($name) -and $remaining[$name] -gt 0) {
        $remaining[$name]--
        continue
    }
    if ($name -match '^([^(]+)\(.*\)$') {
        $method = $Matches[1]
        if ($expanded.Contains($method)) { continue }
        if ($remaining[$method] -eq 1) {
            $remaining[$method]--
            [void]$expanded.Add($method)
            continue
        }
    }
    $extra.Add($name)
}
$missing = @($remaining.Keys | Where-Object { $remaining[$_] -gt 0 })
$summary = $report.TestRun.ResultSummary
$ok = $exitCode -eq 0 -and $results.Count -gt 0 -and !$failed.Count -and !$missing.Count -and !$extra.Count -and
    $summary.outcome -in 'Completed','Passed' -and $summary.Counters.total -eq $results.Count -and
    $summary.Counters.passed -eq $results.Count
[ordered]@{
    suite = $plan.suite; ok = $ok; discovered = $plan.tests.Count; executed = $results.Count
    passed = $results.Count - $failed.Count; exitCode = $exitCode; outcome = $summary.outcome
    missing = $missing; extra = $extra; otherOutcomes = @($failed | Select-Object testName, outcome)
} | ConvertTo-Json -Depth 4 | Tee-Object -FilePath "$ResultsDirectory/summary.json"
if (!$ok) { throw "Check $($plan.suite) execution, skips and discovery mismatches." }
