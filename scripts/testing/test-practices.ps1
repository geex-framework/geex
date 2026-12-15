[CmdletBinding()]
param(
    [string]$TemplateRoot,
    [string]$TemplateSchema,
    [string]$PlatformRoot,
    [string]$PlatformSchema,
    [string]$PurchaseOrderRoot,
    [string]$PurchaseOrderSchema,
    [string]$RunId = ('practices-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
if ($RunId -notmatch '^[a-zA-Z0-9][\w.-]*$') { throw 'Invalid RunId' }
$evidence = Join-Path $root ".test-evidence/$RunId"
New-Item -ItemType Directory -Path $evidence -ErrorAction Stop | Out-Null

function Invoke-PracticeStep([string]$Step, [string]$Program, [string[]]$Arguments) {
    $log = Join-Path $evidence "$Step.log"
    $entry = [ordered]@{ invocationId = $Step; cwd = (Get-Location).Path; executable = $Program;
        arguments = $Arguments; start = Get-Date -Format o; output = "$Step.log" }
    & $Program @Arguments *> $log
    $entry.exitCode = $LASTEXITCODE
    $entry.end = Get-Date -Format o
    $entry.sha256 = (Get-FileHash -LiteralPath $log).Hash
    $entry | ConvertTo-Json -Depth 5 | Set-Content "$evidence/$Step.json"
    if ($entry.exitCode) { Get-Content $log -Tail 30; throw "$Step failed ($($entry.exitCode))" }
    Write-Host "$Step passed, $log"
}

$hosts = @(
    @{ name = 'TEMPLATE'; source = $TemplateRoot; schema = $TemplateSchema },
    @{ name = 'PLATFORM'; source = $PlatformRoot; schema = $PlatformSchema },
    @{ name = 'PURCHASE'; source = $PurchaseOrderRoot; schema = $PurchaseOrderSchema }
)
$previous = @{}
Push-Location $root
try {
    foreach ($target in $hosts) {
        $name = $target.name
        if ([bool]$target.source -ne [bool]$target.schema) { throw "Supply both the source root and schema for $name" }
        foreach ($key in 'ROOT','SCHEMA') {
            $variable = "GEEX_${name}_$key"
            $previous[$variable] = [Environment]::GetEnvironmentVariable($variable)
            $inputPath = if ($key -eq 'ROOT') { $target.source } else { $target.schema }
            $resolved = if ($inputPath) { (Resolve-Path -LiteralPath $inputPath).Path }
            [Environment]::SetEnvironmentVariable($variable, $resolved)
        }
        if (!$target.source) { continue }
        $target.schema = (Resolve-Path -LiteralPath $target.schema).Path
        $target.source = (Resolve-Path -LiteralPath $target.source).Path
        $target.schemaHash = (Get-FileHash -LiteralPath $target.schema).Hash
    }
    $hosts | ConvertTo-Json | Set-Content "$evidence/hosts.json"
    $pnpm = @('--dir','frontend_libs','--filter','@geexcode/geex-angular')
    Invoke-PracticeStep 'build-angular' 'pnpm' ($pnpm + @('run','build'))
    Invoke-PracticeStep 'test-angular' 'pnpm' ($pnpm + 'test')
    Invoke-PracticeStep 'test-evidence' 'node' @('--test','scripts/testing/test-practice-evidence.test.mjs')
    Invoke-PracticeStep 'test-cli' 'pnpm' @('--dir','frontend_libs','--filter','@geexcode/geex-module-schematics','test')
    foreach ($target in $hosts) {
        if (!$target.source) { continue }
        Push-Location $target.source
        try {
            Invoke-PracticeStep "check-$($target.name)" 'node' @(
                "$root/frontend_libs/geex-module-schematics/bin/geex.mjs", 'check', '--schema', $target.schema, '--json'
            )
        } finally { Pop-Location }
    }
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    Pop-Location
}
