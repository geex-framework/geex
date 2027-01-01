[CmdletBinding()]
param(
    [string]$FrameworkSchema,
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

. "$PSScriptRoot/invoke-practice-step.ps1"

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
    $pnpm = @('--dir','frontend_libs')
    if ($FrameworkSchema) {
        Invoke-PracticeStep $evidence 'build-libraries' 'pnpm' ($pnpm + @('-r','--workspace-concurrency=2','run','build'))
        Invoke-PracticeStep $evidence 'build-backups-page' 'pnpm' ($pnpm + @('--filter','@geexcode/geex-extensions-backups','run','build:page'))
        & "$PSScriptRoot/test-packages.ps1" -FrameworkSchema $FrameworkSchema -Evidence $evidence
    } else {
        $angular = $pnpm + @('--filter','@geexcode/geex-angular')
        Invoke-PracticeStep $evidence 'build-angular' 'pnpm' ($angular + @('run','build'))
        Invoke-PracticeStep $evidence 'test-angular' 'pnpm' ($angular + 'test')
        Invoke-PracticeStep $evidence 'test-cli' 'pnpm' ($pnpm + @('--filter','@geexcode/geex-module-schematics','test'))
    }
    Invoke-PracticeStep $evidence 'test-evidence' 'node' @('--test','--test-reporter=tap','scripts/testing/test-practice-evidence.test.mjs')
    & "$PSScriptRoot/check-node-results.ps1" -Log "$evidence/test-evidence.log"
    foreach ($target in $hosts) {
        if (!$target.source) { continue }
        Push-Location $target.source
        try {
            Invoke-PracticeStep $evidence "check-$($target.name)" 'node' @(
                "$root/frontend_libs/geex-module-schematics/bin/geex.mjs", 'check', '--schema', $target.schema, '--json'
            )
        } finally { Pop-Location }
    }
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    Pop-Location
}
