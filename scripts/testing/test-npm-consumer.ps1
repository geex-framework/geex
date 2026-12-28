#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $FrameworkSchema,
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [string] $Libraries = 'frontend_libs',
    [switch] $Upgrade
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/invoke-practice-step.ps1"
if ((Resolve-Path scripts/testing).Path -ne $PSScriptRoot) { throw 'Run from the Geex repository root.' }
$schema = (Resolve-Path $FrameworkSchema).Path
$results = (New-Item -ItemType Directory $ResultsDirectory).FullName
$feed = (New-Item -ItemType Directory "$results/feed").FullName
$admin = (New-Item -ItemType Directory "$results/shop/client/admin/ClientApp").FullName
$fixture = "$PSScriptRoot/fixtures/shipping"
$cli = 'geex-module-schematics'
$plan = @('geex-angular','geex-extensions-mocking',$cli)
$previous = if ($Upgrade) { '10.1.1' }
$scenario = if ($Upgrade) { 'Upgrade a customized Mocking installation and use its new operations' }
    else { 'Install a terminal, sync a customized query and regenerate the typed menu' }
@{ case = $scenario; previous = $previous
    packages = $plan; schema = (Get-FileHash $schema).Hash } | ConvertTo-Json | Set-Content "$results/plan.json"

$dependencies = [ordered]@{
    '@graphql-codegen/cli' = '6.0.0'
    '@graphql-codegen/near-operation-file-preset' = '3.1.0'
    '@graphql-codegen/typescript' = '5.0.0'
    '@graphql-codegen/typescript-operations' = '5.0.0'
    '@graphql-codegen/typed-document-node' = '6.0.0'
    '@graphql-typed-document-node/core' = '3.2.0'
    '@types/node' = '24.10.1'
    'esbuild' = '0.25.12'
    'graphql' = '16.11.0'
    'graphql-tag' = '2.12.6'
    'json5' = '2.2.3'
    'typescript' = '5.8.3'
}
foreach ($name in $plan) {
    $source = if ($name -eq $cli) { "frontend_libs/$name" } else { "$Libraries/$name" }
    $source = (Resolve-Path $source).Path
    $manifest = Get-Content "$source/package.json" -Raw | ConvertFrom-Json
    if ($manifest.name -ne "@geexcode/$name") { throw "Wrong package at $source." }
    Invoke-PracticeStep $results "pack-$name" npm @('pack',$source,'--pack-destination',$feed,'--ignore-scripts')
    $archive = "geexcode-$name-$($manifest.version).tgz"
    if (!(Test-Path "$feed/$archive")) { throw "Missing $archive." }
    $dependencies[$manifest.name] = "file:../../../../feed/$archive"
}
New-Item -ItemType Directory "$results/shop/server/Shop.Server","$admin/src/app/modules" | Out-Null
'<Project Sdk="Microsoft.NET.Sdk.Web" />' | Set-Content "$results/shop/server/Shop.Server/Shop.Server.csproj"
@'
export const installedModules = {
} as const;
export const authenticatedModuleChildren: Routes = [];
export const defaultMenus = [
  { i18n: "Common.menu.systemConfig", children: [] },
  { i18n: "Common.menu.systemModules", children: [] },
];
function pickModuleI18n(locale) { return {}; }
'@ | Set-Content "$admin/src/app/modules/module-registry.ts"
Copy-Item -LiteralPath "$fixture/codegen.yml" -Destination "$admin/.graphqlrc.yml"
Copy-Item -LiteralPath "$fixture/operation-client.ts","$fixture/build-client.cjs" -Destination $admin

$pnpm = @('--dir',$admin)
$install = $pnpm + @('install','--ignore-scripts','--config.auto-install-peers=false')
$geex = $pnpm + @('exec','geex')
function Install-ClientPackages([string] $Step, [System.Collections.IDictionary] $Packages) {
    @{ private = $true; dependencies = $Packages } | ConvertTo-Json | Set-Content "$admin/package.json"
    Invoke-PracticeStep $results $Step pnpm ($install + '--no-frozen-lockfile')
}

if ($Upgrade) {
    $module = 'mocking'
    $path = "src/app/modules/$module"
    $released = @{}
    foreach ($package in $plan) { $released["@geexcode/$package"] = $previous }
    Install-ClientPackages 'install-previous' $released
    Invoke-PracticeStep $results add pnpm ($geex + @('add',$module,'--no-dry-run'))
} else {
    $module = 'terminal'
    $path = "src/app/plugins/$module"
    Install-ClientPackages 'install' $dependencies
    Invoke-PracticeStep $results add pnpm ($geex + @('add',$module,'--template=mocking','--path=src/app/plugins','--no-dry-run'))
}

$ts = Get-Content "$fixture/tsconfig.json" -Raw | ConvertFrom-Json
$ts.compilerOptions.paths.'@/terminal/*' = @("./$path/*")
$ts | ConvertTo-Json -Depth 6 | Set-Content "$admin/tsconfig.json"
$translation = "$admin/$path/i18n/en-US.ts"
$operation = "$admin/$path/graphql/operations.gql"
$messages = Get-Content -LiteralPath $translation -Raw
$messages.Replace('title: "Mocking"', 'title: "Receiving desk"') | Set-Content -LiteralPath $translation
$expected = (Get-FileHash $translation).Hash
$sync = $geex + @('sync',$module,'--no-dry-run')
if ($Upgrade) {
    if (Test-Path $operation) { throw 'The released module must predate the new operations.' }
    Install-ClientPackages 'install' $dependencies
    Invoke-PracticeStep $results upgrade pnpm $sync
    if (!(Test-Path $operation)) { throw 'Sync did not supply the new GraphQL operations.' }
}
@'

query terminalProfiles($token: String!) {
  profiles: mockWechatAuthorizeProfiles(token: $token) { name: nickname }
}
'@ | Add-Content $operation
$custom = (Get-FileHash $operation).Hash
Invoke-PracticeStep $results sync pnpm $sync
if ((Get-FileHash $operation).Hash -ne $custom -or (Get-FileHash $translation).Hash -ne $expected) {
    throw 'Sync lost the local query or translation.'
}
Invoke-PracticeStep $results frozen pnpm ($install + @('--offline','--frozen-lockfile'))
$check = $geex + @('check','--schema',$schema,'--json')
Invoke-PracticeStep $results generate pnpm ($check + '--write')
Invoke-PracticeStep $results verify pnpm $check
Invoke-PracticeStep $results compile pnpm ($pnpm + @('exec','tsc','--noEmit'))
Invoke-PracticeStep $results bundle node @("$admin/build-client.cjs")
Invoke-PracticeStep $results menu node @("$admin/output/operation-client.cjs",$schema)
@{ previous = $previous; packages = @(Get-ChildItem "$feed/*.tgz" | Get-FileHash | Select-Object Path,Hash)
    checks = (Get-Content "$results/verify.log" -Raw | ConvertFrom-Json).checks
    menu = (Get-Content "$results/menu.log" -Raw | ConvertFrom-Json) } |
    ConvertTo-Json -Depth 5 | Set-Content "$results/summary.json"
