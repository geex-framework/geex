#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $Build,
    [Parameter(Mandatory)][string] $Project,
    [Parameter(Mandatory)][string] $Feed,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory,ParameterSetName='Compile')][string] $ExpectedAnalyzer,
    [Parameter(Mandatory,ParameterSetName='Restore')][switch] $PackagesOnly
)

$ErrorActionPreference = 'Stop'
$assets = Get-Content "$Build/obj/$Project/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$packages = foreach ($key in $assets.libraries.Keys) {
    $name, $selected = $key.Split('/')
    if ($name -notmatch '^(Geex\.|MediatX($|\.))') { continue }
    $archive = "$Feed/$name.$Version.nupkg"
    $hash = [Convert]::ToBase64String([Convert]::FromHexString((Get-FileHash $archive -Algorithm SHA512).Hash))
    if ($selected -ne $Version -or $assets.libraries[$key].sha512 -cne $hash) {
        throw "The consumer did not restore the local $name archive."
    }
    [ordered]@{ name = $name; sha512 = $hash }
}
if (!$packages) { throw "No Geex packages in $Project." }
if ($PackagesOnly) { return [pscustomobject]@{ packages = @($packages) } }
$analyzer = @(Get-Content "$Build/analyzers.txt" | Where-Object { (Split-Path $_ -Leaf) -eq 'Geex.Analyzer.dll' })
if ($analyzer.Count -ne 1 -or (Get-FileHash $analyzer[0]).Hash -ne
    (Get-FileHash $ExpectedAnalyzer).Hash) {
    throw "$Project did not compile with the candidate analyzer."
}
if ('Geex.Analyzer' -notin $packages.name) { throw "Missing Geex.Analyzer in $Project." }
[pscustomobject]@{ packages = @($packages); analyzer = $analyzer[0] }
