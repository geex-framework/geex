#requires -Version 7.3
param(
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]+$')][string] $Purpose,
    [ValidateSet('Data','Redis','Orm','RabbitMQ')][string] $Services = 'Data',
    [Parameter(Mandatory)][scriptblock] $Run
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ((Resolve-Path 'scripts/testing').Path -ne $PSScriptRoot) { throw 'Run from the Geex repository root.' }
$context = docker context show
$endpoint = docker context inspect $context --format '{{.Endpoints.docker.Host}}'
if ($endpoint -notmatch '^(npipe|unix)://') { throw 'Use a local Docker engine.' }
$project = "geex-$Purpose-" + [guid]::NewGuid().ToString('N')
$engine = @('--context', $context)
[string[]]$targets = switch ($Services) {
    'Data' { 'mongo'; 'redis' }
    'Orm' { 'mongo' }
    'Redis' { 'redis' }
    'RabbitMQ' { 'mongo'; 'broker' }
}
$compose = $engine + @('compose','-p',$project,'-f',"$PSScriptRoot/services.compose.yaml")
if ('broker' -in $targets) {
    $compose += @('-f','framework_modules/Geex.MediatX/tests/MediatX.RabbitMQ.Tests/compose.yaml')
}
$out = (New-Item -ItemType Directory -Path $ResultsDirectory).FullName

# Each replica-set member must advertise a port reachable from both MongoDB and the host.
$ports = @()
try {
    if ($Services -eq 'RabbitMQ') {
        $env:GEEX_RABBITMQ_TEST_PASSWORD = [guid]::NewGuid().ToString('N')
    }
    $env:GEEX_TEST_MONGO_COMMANDS = if ($Services -eq 'Orm') { '1' } else { '0' }
    $ports = 1..2 | ForEach-Object { [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0) }
    foreach ($listener in $ports) { $listener.Start() }
    $env:GEEX_TEST_MONGO_PORT = $ports[0].LocalEndpoint.Port
    $env:GEEX_TEST_REDIS_PORT = $ports[1].LocalEndpoint.Port
    $configuration = docker @compose config --format json | ConvertFrom-Json
    if ($configuration.name -ne $project -or (docker @compose ps -aq) -or
        (docker @engine network ls -q --filter "name=$project") -or
        (docker @engine volume ls -q --filter "name=$project")) { throw 'Compose project in use.' }
    foreach ($target in $targets) {
        $service = $configuration.services.$target
        if ($service.volumes -or !$service.tmpfs -or $service.ports.host_ip -ne '127.0.0.1') { throw 'Unexpected storage or binding.' }
        docker @engine image inspect $service.image --format '{{.Id}}' | Add-Content "$out/images.txt"
    }
    if ($Services -eq 'RabbitMQ') { $configuration.services.broker.environment.RABBITMQ_DEFAULT_PASS = '[redacted]' }
    $configuration | ConvertTo-Json -Depth 12 | Set-Content "$out/compose.json"
} finally {
    foreach ($listener in $ports) { $listener.Stop() }
}

Write-Host "Running $project in $out"
try {
    docker @compose up -d --pull never --wait --wait-timeout 90 @targets
    $ids = @(docker @compose ps -q)
    $ids | Set-Content "$out/containers.txt"
    if ($ids.Count -ne $targets.Count) { throw 'Missing test service.' }
    if ('mongo' -in $targets) {
        $mongoPort = $env:GEEX_TEST_MONGO_PORT
        $shell = $compose + @('exec','-T','mongo','mongosh','--quiet','--port',$mongoPort,'--eval')
        docker @shell "rs.initiate({_id:'rs0',members:[{_id:0,host:'127.0.0.1:$mongoPort'}]})"
        $deadline = [DateTime]::UtcNow.AddSeconds(40)
        while ((docker @shell 'db.hello().isWritablePrimary') -ne 'true') {
            if ([DateTime]::UtcNow -gt $deadline) { throw 'MongoDB primary not ready.' }
            Start-Sleep -Milliseconds 500
        }
    }
    if ($Services -eq 'RabbitMQ') {
        $address = docker @compose port broker 5672
        if ($address -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Check the broker binding.' }
        $env:GEEX_RABBITMQ_TEST_PORT = $Matches[1]
        $env:GEEX_RABBITMQ_TEST_VHOST = "geex_test_$project"
        $env:GEEX_RABBITMQ_TEST_MONGO_PORT = $mongoPort
        & $Run ([pscustomobject]@{ Output = $out; MongoPort = $mongoPort })
        return
    }
    if ($Services -eq 'Orm') {
        $process = docker @shell 'db.hello().topologyVersion.processId.toString()'
        if ($process -notmatch '^[0-9a-f]{24}$') { throw 'Missing MongoDB process ID.' }
        & $Run ([pscustomobject]@{ Output = $out; MongoPort = $mongoPort; MongoProcessId = $process })
        return
    }
    if ((docker @compose exec -T redis redis-cli PING) -ne 'PONG') { throw 'Redis not ready.' }

    $redisId = (docker @compose exec -T redis redis-cli INFO server | Select-String '^run_id:').Line.Split(':')[1].Trim()
    if ($redisId -notmatch '^[0-9a-f]{40}$') { throw 'Missing Redis run ID.' }
    & $Run ([pscustomobject]@{
        Output = $out
        MongoPort = $mongoPort
        RedisPort = $env:GEEX_TEST_REDIS_PORT
        RedisRunId = $redisId
    })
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
