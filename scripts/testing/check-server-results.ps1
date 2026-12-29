param([Parameter(Mandatory)][string] $ResultsDirectory)
$ErrorActionPreference = 'Stop'

$plan = Get-Content -LiteralPath "$ResultsDirectory/plan.json" -Raw | ConvertFrom-Json
$exitCode = (Get-Content -LiteralPath "$ResultsDirectory/execute.json" -Raw | ConvertFrom-Json).exitCode
[xml]$report = Get-Content -LiteralPath "$ResultsDirectory/run.trx" -Raw
$results = @($report.SelectNodes('/*[local-name()="TestRun"]/*[local-name()="Results"]/*[local-name()="UnitTestResult"]'))
$failed = @($results | Where-Object outcome -ne 'Passed')

# Repeated display names are legal. xUnit may also discover one MemberData method and run many rows.
$remaining = [Collections.Generic.Dictionary[string,Collections.Generic.Queue[int]]]::new([StringComparer]::Ordinal)
$expanded = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
$extra = [Collections.Generic.List[string]]::new()
for ($i = 0; $i -lt $plan.tests.Count; $i++) {
    $name = $plan.tests[$i]
    if (!$remaining.ContainsKey($name)) { $remaining[$name] = [Collections.Generic.Queue[int]]::new() }
    $remaining[$name].Enqueue($i)
}
$records = foreach ($result in $results) {
    $name = $result.testName
    $index = $null
    if ($remaining[$name].Count) {
        $index = $remaining[$name].Dequeue()
    } elseif ($name -match '^([^(]+)\(.*\)$') {
        $method = $Matches[1]
        if ($expanded.ContainsKey($method)) {
            $index = $expanded[$method]
        } elseif ($remaining[$method].Count -eq 1) {
            $index = $remaining[$method].Dequeue()
            $expanded[$method] = $index
        }
    }
    if ($null -eq $index) { $extra.Add($name) }

    # Keep deferred row arguments, stdout and failure details in the local TRX.
    [ordered]@{
        planIndex = $index; testId = $result.testId; executionId = $result.executionId
        startTime = $result.startTime; endTime = $result.endTime; duration = $result.duration
        outcome = $result.outcome
    } | ConvertTo-Json -Compress
}
$records | Set-Content -LiteralPath "$ResultsDirectory/results.jsonl" -Encoding utf8
$missing = @($remaining.Keys | Where-Object { $remaining[$_].Count })
$summary = $report.TestRun.ResultSummary
$ok = $exitCode -eq 0 -and $results.Count -gt 0 -and !$failed.Count -and !$missing.Count -and !$extra.Count -and
    $summary.outcome -in 'Completed','Passed' -and $summary.Counters.total -eq $results.Count -and
    $summary.Counters.passed -eq $results.Count
[ordered]@{
    suite = $plan.suite; ok = $ok; discovered = $plan.tests.Count; executed = $results.Count
    trxSha256 = (Get-FileHash -LiteralPath "$ResultsDirectory/run.trx").Hash.ToLowerInvariant()
    passed = $results.Count - $failed.Count; exitCode = $exitCode; outcome = $summary.outcome
    missing = $missing; extra = $extra; otherOutcomes = @($failed | Select-Object testName, outcome)
} | ConvertTo-Json -Depth 4 | Tee-Object -FilePath "$ResultsDirectory/summary.json"
if (!$ok) { throw "Check $($plan.suite) execution, skips and discovery mismatches." }
