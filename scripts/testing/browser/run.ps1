#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [string] $TestNamePattern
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
$context = docker context show
$endpoint = docker context inspect $context --format '{{.Endpoints.docker.Host}}'
if ($endpoint -notmatch '^(npipe|unix)://') { throw 'Use a local Docker engine.' }
$project = 'geex-browser-' + [guid]::NewGuid().ToString('N')
$engine = @('--context', $context)
$compose = $engine + @('compose','-f',"$PSScriptRoot/compose.yaml",'-p',$project)
$out = (New-Item -ItemType Directory -Path $ResultsDirectory).FullName
$env:GEEX_BROWSER_EVIDENCE = "$out/trace"
$env:GEEX_BROWSER_REDIS_DATABASE = '12'

# Each replica-set member must advertise a port reachable from both MongoDB and the host.
$ports = 1..2 | ForEach-Object { [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0) }
try {
    foreach ($listener in $ports) { $listener.Start() }
    $env:GEEX_BROWSER_MONGO_PORT = $ports[0].LocalEndpoint.Port
    $env:GEEX_BROWSER_REDIS_PORT = $ports[1].LocalEndpoint.Port
    $configuration = docker @compose config --format json | ConvertFrom-Json
    if ($configuration.name -ne $project -or (docker @compose ps -aq) -or
        (docker @engine network ls -q --filter "name=$project") -or
        (docker @engine volume ls -q --filter "name=$project")) { throw 'Compose project in use.' }
    foreach ($service in $configuration.services.PSObject.Properties.Value) {
        if ($service.volumes -or !$service.tmpfs -or $service.ports.host_ip -ne '127.0.0.1') { throw 'Unexpected storage or binding.' }
        docker @engine image inspect $service.image --format '{{.Id}}' | Add-Content "$out/images.txt"
    }
    $configuration | ConvertTo-Json -Depth 12 | Set-Content "$out/compose.json"
} finally {
    foreach ($listener in $ports) { $listener.Stop() }
}

Write-Host "Running $project in $out"
try {
    docker @compose up -d --pull never --wait --wait-timeout 90
    $ids = @(docker @compose ps -q)
    if ($ids.Count -ne 2) { throw 'Missing MongoDB or Redis.' }
    $ids | Set-Content "$out/containers.txt"
    $mongoPort = $env:GEEX_BROWSER_MONGO_PORT
    $shell = $compose + @('exec','-T','mongo','mongosh','--quiet','--port',$mongoPort,'--eval')
    docker @shell "rs.initiate({_id:'rs0',members:[{_id:0,host:'127.0.0.1:$mongoPort'}]})"
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    while ((docker @shell 'db.hello().isWritablePrimary') -ne 'true') {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'MongoDB primary not ready.' }
        Start-Sleep -Milliseconds 500
    }
    if ((docker @compose exec -T redis redis-cli PING) -ne 'PONG') { throw 'Redis not ready.' }

    $nodeArgs = @('--test','--test-reporter=tap','--test-reporter-destination=stdout',
        '--test-reporter=junit',"--test-reporter-destination=$out/browser.xml")
    if ($TestNamePattern) { $nodeArgs += "--test-name-pattern=$TestNamePattern" }
    $nodeArgs += 'scripts/testing/browser/browser.test.mjs'
    # Playwright's ANSI call log otherwise makes failing JUnit XML invalid on Windows.
    $env:FORCE_COLOR = '0'
    node @nodeArgs 2>&1 | Tee-Object -FilePath "$out/result.log"
    [xml]$report = Get-Content -LiteralPath "$out/browser.xml" -Raw
    if (!$report.SelectSingleNode('//testcase[@file]') -or !(Test-Path "$out/trace/context-*/test.txt")) {
        throw 'No browser scenarios were executed.'
    }
} finally {
    $current = @(docker @compose ps -aq)
    foreach ($id in $current) {
        $task = docker @engine inspect $id --format '{{index .Config.Labels "geex.task"}}'
        if ($task -ne $project -or ($ids -and $id -notin $ids)) { throw "Check ownership of $id before cleanup." }
    }
    $network = docker @engine network ls --filter "name=^${project}_default$" -q
    if ($network) {
        $clients = docker @engine network inspect $network --format '{{json .Containers}}' | ConvertFrom-Json -AsHashtable
        foreach ($id in $clients.Keys) {
            if ($id -notin $current) { throw "Another client is using $project." }
        }
    }
    docker @compose down
    if ((docker @compose ps -aq) -or (docker @engine network ls -q --filter "name=$project") -or
        (docker @engine volume ls -q --filter "name=$project")) { throw "Check remaining resources of $project." }
}
