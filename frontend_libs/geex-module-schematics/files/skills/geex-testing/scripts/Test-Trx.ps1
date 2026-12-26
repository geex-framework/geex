[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$ExpectedCount,
    [string[]]$RequiredName = @()
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Path
$report = [xml]::new()
$report.Load($file.FullName)
$run = $report.DocumentElement
if ($run.LocalName -ne 'TestRun') { throw '输入文件缺少 TRX TestRun 根节点.' }

$summary = $run.SelectNodes("./*[local-name()='ResultSummary']")
if ($summary.Count -ne 1) { throw '需要唯一的 ResultSummary.' }
$outcome = $summary[0].GetAttribute('outcome')
if ($outcome -cnotin 'Completed','Passed') { throw "运行未通过, outcome=$outcome" }
$counters = $summary[0].SelectSingleNode("./*[local-name()='Counters']")
if (!$counters) { throw '缺少 Counters.' }
foreach ($name in 'total','executed','passed','failed') {
    $expected = if ($name -eq 'failed') { 0 } else { $ExpectedCount }
    $actual = $counters.GetAttribute($name)
    if ($actual -ne [string]$expected) { throw "$name=$actual, 预期 $expected." }
}
foreach ($name in 'error','timeout','aborted','inconclusive','passedButRunAborted','notRunnable',
                  'notExecuted','disconnected','inProgress','pending') {
    if ($counters.HasAttribute($name) -and $counters.GetAttribute($name) -ne '0') {
        throw "$name=$($counters.GetAttribute($name)), 预期 0."
    }
}

$rows = $run.SelectNodes("./*[local-name()='Results']/*")
if ($rows.Count -ne $ExpectedCount) { throw "报告包含 $($rows.Count) 条结果, 预期 $ExpectedCount." }
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($row in $rows) {
    if ($row.LocalName -ne 'UnitTestResult' -or $row.SelectSingleNode("./*[local-name()='InnerResults']")) {
        throw '该报告包含分组或嵌套结果, 请按原执行器的格式核验.'
    }
    $id = $row.GetAttribute('executionId')
    $test = $row.GetAttribute('testName')
    if ([string]::IsNullOrWhiteSpace($id) -or !$seen.Add($id)) { throw "缺少或重复的 executionId [$id]." }
    if ([string]::IsNullOrWhiteSpace($test) -or $row.GetAttribute('outcome') -cne 'Passed') {
        throw "用例 [$test] 未通过或缺少名称."
    }
    [void]$names.Add($test)
}
foreach ($test in $RequiredName) {
    if (!$names.Contains($test)) { throw "未找到预期用例 [$test]." }
}
Write-Output "$($file.Name) 通过 $($rows.Count)/$ExpectedCount, 已核对 $($RequiredName.Count) 个指定名称."
