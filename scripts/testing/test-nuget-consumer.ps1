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

$results = (New-Item -ItemType Directory $ResultsDirectory).FullName
$feed = (New-Item -ItemType Directory "$results/feed").FullName
$version = '11.0.0-test.' + [guid]::NewGuid().ToString('N')
$consumer = "$results/consumer"
$previous = '10.1.1'
$project = 'scripts/testing/fixtures/shipping/Shipping.csproj'
@{ case = 'Restore the shipping desk and dispatch pickup and courier parcels'
    upgrade = 'Read pickup and courier orders saved by the released shipping desk'
    previous = $previous; version = $version } |
    ConvertTo-Json | Set-Content "$results/plan.json"

Invoke-PracticeStep $results build-previous dotnet @('build',$project,'-c','Release','--artifacts-path',
    "$results/previous","-p:CandidateVersion=$previous",'-v:q')
Invoke-PracticeStep $results dispatch dotnet @("$results/previous/bin/Shipping/release/Shipping.dll")

Invoke-PracticeStep $results pack pwsh @('-NoProfile','-File','scripts/pack-nuget.ps1','-Version',$version,
    '-ArtifactsPath',"$server/build",'-OutputDirectory',$feed)
Invoke-PracticeStep $results build dotnet @('build',$project,
    '-c','Release','--artifacts-path',$consumer,"-p:CandidateVersion=$version","-p:RestoreAdditionalProjectSources=$feed",'-v:q')

$assets = Get-Content "$consumer/obj/Shipping/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$packages = foreach ($key in $assets.libraries.Keys) {
    $name, $selected = $key.Split('/')
    if ($name -notmatch '^(Geex\.|MediatX($|\.))') { continue }
    $archive = "$feed/$name.$version.nupkg"
    $hash = [Convert]::ToBase64String([Convert]::FromHexString((Get-FileHash $archive -Algorithm SHA512).Hash))
    if ($selected -ne $version -or $assets.libraries[$key].sha512 -cne $hash) {
        throw "The consumer did not restore the local $name archive."
    }
    [ordered]@{ name = $name; sha512 = $hash }
}
$analyzer = @(Get-Content "$consumer/analyzers.txt" | Where-Object { (Split-Path $_ -Leaf) -eq 'Geex.Analyzer.dll' })
if ($analyzer.Count -ne 1 -or (Get-FileHash $analyzer[0]).Hash -ne
    (Get-FileHash "$server/build/bin/Geex.Analyzer/release/Geex.Analyzer.dll").Hash) {
    throw 'The shipping desk did not compile with the candidate analyzer.'
}
Invoke-PracticeStep $results shipping dotnet @("$consumer/bin/Shipping/release/Shipping.dll")
Invoke-PracticeStep $results receive dotnet @("$consumer/bin/Shipping/release/Shipping.dll","$results/dispatch.log")
@{ version = $version; packages = $packages; analyzer = $analyzer[0]
    orders = (Get-Content "$results/shipping.log" -Raw | ConvertFrom-Json)
    previous = $previous; received = (Get-Content "$results/receive.log" -Raw | ConvertFrom-Json) } |
    ConvertTo-Json -Depth 5 | Set-Content "$results/summary.json"
