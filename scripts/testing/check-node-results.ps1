param([Parameter(Mandatory)][string] $Log)
$ErrorActionPreference = 'Stop'
$stats = @{}
foreach ($line in Get-Content -LiteralPath $Log) {
    if ($line -match '^# (tests|pass|fail|cancelled|skipped|todo) (\d+)$') {
        $name = $Matches[1]
        if ($stats.ContainsKey($name)) { throw "Multiple TAP summaries in $Log." }
        $stats[$name] = [int]$Matches[2]
    }
}
if ($stats.Count -ne 6 -or !$stats.tests -or $stats.tests -ne $stats.pass -or
    $stats.fail -or $stats.cancelled -or $stats.skipped -or $stats.todo) {
    throw "Check missing, skipped or failing tests in $Log."
}
$stats.pass
