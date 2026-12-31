#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [string] $TestNamePattern,
    [ValidateSet('chromium','chrome','msedge','firefox','webkit')]
    [string] $Browser = 'chromium',
    [ValidateSet('1366x900','1280x720','1920x1080')]
    [string] $Viewport = '1366x900'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ((Resolve-Path 'scripts/testing/browser').Path -ne $PSScriptRoot) { throw 'Run from the Geex repository root.' }
if (!$env:GEEX_BROWSER_HOST -or !(Test-Path -LiteralPath $env:GEEX_BROWSER_HOST -PathType Leaf)) {
    throw 'Build the test host and set GEEX_BROWSER_HOST.'
}
foreach ($file in 'app.js','app.css','index.html') {
    if (!$env:GEEX_BROWSER_OUTPUT -or !(Test-Path -LiteralPath "$env:GEEX_BROWSER_OUTPUT/$file" -PathType Leaf)) {
        throw 'Build the browser app in GEEX_BROWSER_OUTPUT.'
    }
}
if ($env:GEEX_BROWSER_MONGO_IMAGE) { $env:GEEX_TEST_MONGO_IMAGE = $env:GEEX_BROWSER_MONGO_IMAGE }
if ($env:GEEX_BROWSER_REDIS_IMAGE) { $env:GEEX_TEST_REDIS_IMAGE = $env:GEEX_BROWSER_REDIS_IMAGE }
& "$PSScriptRoot/../with-test-services.ps1" -ResultsDirectory $ResultsDirectory -Purpose browser -Run {
    param($services)
    $out = $services.Output
    $env:GEEX_BROWSER_EVIDENCE = "$out/trace"
    $env:GEEX_BROWSER_ENGINE = $Browser.ToLowerInvariant()
    $env:GEEX_BROWSER_VIEWPORT = $Viewport
    $env:GEEX_BROWSER_REDIS_DATABASE = '12'
    $env:GEEX_BROWSER_MONGO_PORT = $services.MongoPort
    $env:GEEX_BROWSER_REDIS_PORT = $services.RedisPort

    $nodeArgs = @('--test','--test-reporter=tap','--test-reporter-destination=stdout',
        '--test-reporter=junit',"--test-reporter-destination=$out/browser.xml")
    if ($TestNamePattern) { $nodeArgs += "--test-name-pattern=$TestNamePattern" }
    $nodeArgs += 'scripts/testing/browser/browser.test.mjs'
    # Playwright's ANSI call log otherwise makes failing JUnit XML invalid on Windows.
    $env:FORCE_COLOR = '0'
    node @nodeArgs 2>&1 | Tee-Object -FilePath "$out/result.log"
    $passed = & "$PSScriptRoot/../check-node-results.ps1" -Log "$out/result.log"
    [xml]$report = Get-Content -LiteralPath "$out/browser.xml" -Raw
    $cases = $report.SelectNodes('//testcase[@file]')
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($case in $cases) { [void]$names.Add($case.name) }
    if ($cases.Count -ne $passed -or $names.Count -ne $passed -or $report.SelectSingleNode('//failure|//error|//skipped')) {
        throw 'Browser JUnit cases differ from the successful TAP result.'
    }
    $traces = foreach ($context in Get-ChildItem -LiteralPath "$out/trace" -Directory -Filter 'context-*') {
        $dir = $context.FullName
        if (!(Get-Item -LiteralPath "$dir/trace.zip").Length) { throw "Missing trace in $dir." }
        $name = (Get-Content -LiteralPath "$dir/test.txt" -Raw).Trim()
        $record = Get-Content -LiteralPath "$dir/diagnostics.json" -Raw | ConvertFrom-Json
        if ($record.test -cne $name -or $record.browser -ne $Browser -or $record.viewport -ne $Viewport -or
            $record.traceSha256 -ne (Get-FileHash -LiteralPath "$dir/trace.zip").Hash -or
            $null -eq $record.consoleErrors -or $null -eq $record.pageErrors -or $null -eq $record.failedRequests) {
            throw "Incomplete browser diagnostics in $dir."
        }
        $name
    }
    if (!$names.SetEquals([string[]]@($traces))) {
        throw 'Browser traces do not match the tests that ran.'
    }
}
