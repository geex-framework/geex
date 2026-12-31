#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $FrameworkSchema,
    [Parameter(Mandatory)][string] $Evidence
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/invoke-practice-step.ps1"
$pnpm = @('--dir','frontend_libs')
$previous = @{ NODE_OPTIONS = $env:NODE_OPTIONS }
try {
    $env:NODE_OPTIONS = "$env:NODE_OPTIONS --test-reporter=tap".Trim()
    $schema = (Resolve-Path -LiteralPath $FrameworkSchema).Path
    foreach ($key in 'FRAMEWORK','FAVORITES','PAYMENTS','MOCKING') {
        $name = "GEEX_${key}_SCHEMA"
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $schema)
    }
    Invoke-PracticeStep $evidence 'workspace' 'pnpm' ($pnpm + @('-r','list','--depth','-1','--json'))
    $packages = @(Get-Content "$evidence/workspace.log" -Raw | ConvertFrom-Json |
        Where-Object name -ne '@geexcode/frontend-libs')
    if (!$packages.Count) { throw 'No frontend packages found.' }
    $results = foreach ($package in $packages) {
        $step = 'test-' + (Split-Path $package.path -Leaf)
        Invoke-PracticeStep $evidence $step 'pnpm' ($pnpm + @('--filter',$package.name,'test'))
        $count = & "$PSScriptRoot/check-node-results.ps1" -Log "$evidence/$step.log"
        [ordered]@{ package = $package.name; passed = $count }
    }
    @{ schemaHash = (Get-FileHash $schema).Hash; packages = @($results) } | ConvertTo-Json -Depth 4 | Set-Content "$evidence/summary.json"
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
