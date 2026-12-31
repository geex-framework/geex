#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $ServerResults,
    [Parameter(Mandatory)][string] $ResultsDirectory
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/invoke-practice-step.ps1"
if ((Resolve-Path scripts/testing).Path -ne $PSScriptRoot) { throw 'Run from the Geex repository root.' }
$server = (Resolve-Path -LiteralPath $ServerResults).Path
$receipt = Get-Content "$server/summary.json" -Raw | ConvertFrom-Json
if ($receipt.suite -ne 'Extensions' -or $receipt.ok -ne $true) {
    throw 'Use the successful Extensions build from this candidate.'
}

$schema = (Get-FileHash -LiteralPath "$server/schema.graphql").Hash
$results = (New-Item -ItemType Directory $ResultsDirectory).FullName
$feed = (New-Item -ItemType Directory "$results/feed").FullName
$version = '11.0.0-test.' + [guid]::NewGuid().ToString('N')
$consumer = "$results/consumer"
$previous = '10.1.1'
$project = 'scripts/testing/fixtures/shipping/Shipping.csproj'
@{ case = 'Restore the shipping desk and dispatch pickup and courier parcels'
    upgrade = 'Read pickup and courier orders saved by the released shipping desk'
    previous = $previous; version = $version; schema = $schema } |
    ConvertTo-Json | Set-Content "$results/plan.json"

Invoke-PracticeStep $results build-previous dotnet @('build',$project,'-c','Release','--artifacts-path',
    "$results/previous","-p:CandidateVersion=$previous",'-v:q')
Invoke-PracticeStep $results dispatch dotnet @("$results/previous/bin/Shipping/release/Shipping.dll")

Invoke-PracticeStep $results pack pwsh @('-NoProfile','-File','scripts/pack-nuget.ps1','-Version',$version,
    '-ArtifactsPath',"$server/build",'-OutputDirectory',$feed)
Invoke-PracticeStep $results build dotnet @('build',$project,
    '-c','Release','--artifacts-path',$consumer,"-p:CandidateVersion=$version","-p:RestoreAdditionalProjectSources=$feed",'-v:q')

$build = & "$PSScriptRoot/check-consumer-build.ps1" -Build $consumer -Project Shipping -Feed $feed `
    -Version $version -ExpectedAnalyzer "$server/build/bin/Geex.Analyzer/release/Geex.Analyzer.dll"
Invoke-PracticeStep $results shipping dotnet @("$consumer/bin/Shipping/release/Shipping.dll")
Invoke-PracticeStep $results receive dotnet @("$consumer/bin/Shipping/release/Shipping.dll","$results/dispatch.log")
@{ version = $version; schema = $schema; packages = $build.packages; analyzer = $build.analyzer
    orders = (Get-Content "$results/shipping.log" -Raw | ConvertFrom-Json)
    previous = $previous; received = (Get-Content "$results/receive.log" -Raw | ConvertFrom-Json) } |
    ConvertTo-Json -Depth 5 | Set-Content "$results/summary.json"
