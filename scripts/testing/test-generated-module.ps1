#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $NpmResults,
    [Parameter(Mandatory)][string] $NuGetResults,
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [switch] $WithPayments
)

$ErrorActionPreference = 'Stop'
if ((Resolve-Path scripts/testing).Path -ne $PSScriptRoot) { throw 'Run from the Geex repository root.' }
. "$PSScriptRoot/invoke-practice-step.ps1"
$npm = (Resolve-Path -LiteralPath $NpmResults).Path
$nuget = (Resolve-Path -LiteralPath $NuGetResults).Path
$shop = "$npm/shop"
$admin = "$shop/client/admin/ClientApp"
$client = Get-Content "$npm/summary.json" -Raw | ConvertFrom-Json
$schema = (Get-Content "$npm/plan.json" -Raw | ConvertFrom-Json).schema
$server = Get-Content "$nuget/summary.json" -Raw | ConvertFrom-Json
$version = $server.version
$feed = "$nuget/feed"
if (!$schema -or $schema -cne $server.schema -or $client.menu.profiles[0].name -ne 'Receiving desk' -or
    !(Test-Path "$admin/node_modules/.bin/geex") -or (Test-Path "$shop/server/Shop.Core") -or
    $version -notmatch '^11\.0\.0-test\.[a-f0-9]{32}$') {
    throw 'Use a fresh test-npm-consumer installation and the matching test-nuget-consumer result.'
}
if (Get-ChildItem Env: | Where-Object Name -Match '^(GeexCoreModuleOptions|BlobStorageModuleOptions|PIMS_TEST_DATABASE|ASPNETCORE_|DOTNET_CONTENTROOT)') {
    throw 'Run without inherited application or server overrides.'
}
$settings = (Resolve-Path framework_modules/Geex.Tests).Path
foreach ($file in 'appsettings.json','appsettings.Test.json') {
    $config = Get-Content "$settings/$file" -Raw | ConvertFrom-Json
    if ($config.GeexCoreModuleOptions.Redis.Hosts.Count -ne 1) { throw "Check Redis overrides in $file." }
}

$dispatchOutput = (New-Item -ItemType Directory $ResultsDirectory).FullName
$databaseId = [guid]::NewGuid().ToString('N')
$geex = @('--dir',$admin,'exec','geex')
$core = (New-Item -ItemType Directory "$shop/server/Shop.Core").FullName
$dispatchProject = "$core/Shop.Core.csproj"
$operations = "$admin/src/app/modules/dispatch/graphql/operations.gql"
Copy-Item -LiteralPath "$PSScriptRoot/fixtures/generated/Program.cs" -Destination $core
$payments = if ($WithPayments) { ', typeof(Geex.Extensions.Payments.PaymentsModule)' }
@"
using Geex;
using Geex.Common;
using Geex.Extensions.Mocking;
using Volo.Abp.Modularity;

[DependsOn(typeof(GeexCommonModule), typeof(MockingModule)$payments)]
public class CoreModule : GeexEntryModule<CoreModule> { }
"@ | Set-Content "$core/Core.Module.cs"
@"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Geex.Common" Version="[$version]" />
    <PackageReference Include="Geex.Extensions.Mocking" Version="[$version]" />
    <PackageReference Include="Microsoft.AspNetCore.TestHost" Version="9.0.5" />
    <Content Include="`$(SettingsPath)/appsettings.json;`$(SettingsPath)/appsettings.Test.json" Link="%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
"@ | Set-Content $dispatchProject
# Exercise the candidate generator without changing the CLI's release pin in generated source.
@'
<Project>
  <ItemGroup>
    <PackageReference Update="Geex.Analyzer" Version="[$(CandidateVersion)]" />
  </ItemGroup>
  <Target Name="RecordCompilerInputs" Condition="'$(MSBuildProjectName)' == 'Shop.Dispatch.Core'" AfterTargets="CoreCompile">
    <WriteLinesToFile File="$(ArtifactsPath)/analyzers.txt" Lines="@(Analyzer->'%(FullPath)')" Overwrite="true" />
  </Target>
</Project>
'@ | Set-Content "$shop/server/Directory.Build.targets"

$spec = @{
    project = 'Shop'; module = 'Dispatch'; entity = 'Waybill'; title = '运单'
    fields = @(
        @{name='TrackingNo'; label='单号'; type='string'; create='required'; edit='omit'; list=$true; filter=$true}
        @{name='Destination'; label='目的地'; type='string'; create='required'; edit='required'; list=$true; filter=$false}
    )
}
$extra = @{name='Dock'; label='装卸口'; type='string'; create='optional'; edit='clearable'; list=$true; filter=$true}
@{ case='Add a loading dock to existing waybills and preserve a custom pickup query'
   version=$version; schema=$schema; previous=$client.previous; payments=[bool]$WithPayments
   database="geex_dispatch_$databaseId"; initial=$spec; append=$extra } |
    ConvertTo-Json -Depth 6 | Set-Content "$dispatchOutput/plan.json"

function Invoke-DispatchHost([string] $Stage, $Services) {
    $build = "$dispatchOutput/$Stage"
    Invoke-PracticeStep $dispatchOutput "build-$Stage" dotnet @('build',$dispatchProject,'-c','Release','--artifacts-path',$build,
        "-p:SettingsPath=$settings","-p:CandidateVersion=$version","-p:RestoreAdditionalProjectSources=$feed",'-v:q')
    # The host restore includes both Mocking and the generated project. Only the latter uses the generator.
    $checkBuild = if ($Stage -eq 'catalog') { @{ PackagesOnly = $true } } else { @{ ExpectedAnalyzer = $server.analyzer } }
    $receipt = & "$PSScriptRoot/check-consumer-build.ps1" -Build $build -Project Shop.Core -Feed $feed -Version $version @checkBuild
    if ('Geex.Extensions.Mocking' -notin $receipt.packages.name) { throw 'Missing mock channels in the dispatch host.' }
    $receipt | ConvertTo-Json -Depth 4 | Set-Content "$dispatchOutput/$Stage-packages.json"
    Invoke-PracticeStep $dispatchOutput $Stage dotnet @("$build/bin/Shop.Core/release/Shop.Core.dll",$Stage,$dispatchOutput,
        $Services.MongoPort,$Services.RedisPort,$databaseId,$operations,$WithPayments.ToString())
}

& "$PSScriptRoot/with-test-services.ps1" -Purpose dispatch -ResultsDirectory "$dispatchOutput/services" -Run {
    param($services)
    Invoke-DispatchHost catalog $services
    $spec | ConvertTo-Json -Depth 4 | Set-Content "$shop/dispatch.json"
    $generate = $geex + @('generate','dispatch.json','--no-dry-run','--schema')
    Invoke-PracticeStep $dispatchOutput generate pnpm ($generate + "$dispatchOutput/catalog.graphql")
    @'

query pickupLabel($id: String!) {
  pickupLabel: waybillById(id: $id) { address: destination }
}
'@ | Add-Content $operations
    Invoke-DispatchHost issue $services

    $spec.fields += $extra
    $spec | ConvertTo-Json -Depth 4 | Set-Content "$shop/dispatch.json"
    Invoke-PracticeStep $dispatchOutput append pnpm ($generate + "$dispatchOutput/issue.graphql")
    Invoke-DispatchHost load $services
    $check = $geex + @('check','--json','--schema',"$dispatchOutput/load.graphql")
    Invoke-PracticeStep $dispatchOutput client pnpm ($check + '--write')
    Invoke-PracticeStep $dispatchOutput verify pnpm $check
}

@{ version=$version; channels=(Get-Content "$dispatchOutput/channels.json" -Raw | ConvertFrom-Json)
   issued=(Get-Content "$dispatchOutput/issued.json" -Raw | ConvertFrom-Json)
   dispatch=(Get-Content "$dispatchOutput/dispatch.json" -Raw | ConvertFrom-Json)
   checks=(Get-Content "$dispatchOutput/verify.log" -Raw | ConvertFrom-Json).checks } |
    ConvertTo-Json -Depth 6 | Set-Content "$dispatchOutput/summary.json"
