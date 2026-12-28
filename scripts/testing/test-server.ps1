#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Core','Extensions','Upgrade','Orm','Analyzer','Casbin','Blob','Backups','RabbitMQ')]
    [string] $Suite,
    [ValidatePattern('^[a-zA-Z0-9][\w.-]*$')]
    [string] $RunId = "server-$Suite-$([guid]::NewGuid().ToString('N'))"
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ((Resolve-Path 'scripts/testing').Path -ne $PSScriptRoot) { throw 'Run from the Geex repository root.' }
. "$PSScriptRoot/invoke-practice-step.ps1"
$env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
$outDir = (New-Item -ItemType Directory -Path ".test-evidence/$RunId").FullName
$modules = (Resolve-Path 'framework_modules').Path
$hostProject = 'Geex.Tests/Geex.Tests.csproj'
$projects = @{
    Core = $hostProject
    Extensions = $hostProject
    Upgrade = 'Geex.Upgrade.Tests/Geex.Upgrade.Tests.csproj'
    Orm = 'Geex.MongoDB.Entities/test/Tests.csproj'
    Analyzer = 'Geex.Analyzer.Tests/Geex.Analyzer.Tests.csproj'
    Casbin = 'Geex.Casbin/test/NetCasbin.UnitTest/NetCasbin.UnitTest.csproj'
    Blob = 'Geex.Extensions.BlobStorage/tests/Geex.Extensions.BlobStorage.Tests.csproj'
    Backups = 'Geex.Extensions.Backups/tests/Geex.Extensions.Backups.Tests.csproj'
    RabbitMQ = 'Geex.MediatX/tests/MediatX.RabbitMQ.Tests/MediatX.RabbitMQ.Tests.csproj'
}
$filters = @{
    Core = 'Host!=Extensions&Category!=Performance'
    Extensions = 'Host=Extensions'
    Orm = 'FullyQualifiedName!~TestQueryPerformance&FullyQualifiedName!~MeasureGetTypePerformance&FullyQualifiedName!~cache_performance_test'
}

# The analyzer fixtures locate Geex.Analyzer.TestCode by walking up to the solution.
$artifacts = if ($Suite -eq 'Analyzer') {
    (New-Item -ItemType Directory -Path "$modules/Geex.Analyzer.Tests/obj/$RunId").FullName
} else { "$outDir/build" }
$common = @("$modules/$($projects[$Suite])",'-c','Release','--artifacts-path',$artifacts,'--nologo')
$testArgs = @('test') + $common + @('--no-build','--no-restore','--results-directory',$outDir)
if ($filters[$Suite]) { $testArgs += @('--filter',$filters[$Suite]) }

if (Get-ChildItem Env: | Where-Object Name -Match '^(GeexCoreModuleOptions|BlobStorageModuleOptions|GEEX_(APPROVAL|BACKUP_TEST|BLOB_TEST|ORM_TEST|RABBITMQ_TEST|UPGRADE_TEST|ROLE_SCHEMA)|PIMS_TEST_DATABASE)') {
    throw 'Start a fresh process without application or test connection overrides.'
}
$env:GEEX_BACKUP_TEST_EVIDENCE = "$outDir/backups"
$env:GEEX_BLOB_TEST_EVIDENCE = "$outDir/blobs"
$env:GEEX_RABBITMQ_TEST_EVIDENCE = "$outDir/receiving"
Invoke-PracticeStep $outDir build dotnet (@('build') + $common + @('-v:q'))
Invoke-PracticeStep $outDir discover dotnet ($testArgs + '--list-tests')
$planned = @(Get-Content "$outDir/discover.log" | Where-Object { $_ -match '^    \S' } | ForEach-Object { $_.Trim() })
if (!$planned.Count) { throw "No tests discovered for $Suite." }
@{ suite = $Suite; filter = $filters[$Suite]; tests = $planned } | ConvertTo-Json | Set-Content "$outDir/plan.json"
Write-Host "Discovered $($planned.Count) tests for $Suite."

function Invoke-ServerTests {
    try {
        Invoke-PracticeStep $outDir execute dotnet ($testArgs + @('--logger','trx;LogFileName=run.trx'))
    } catch {
        # Even a failing suite can have a complete TRX. Publish its counts before failing CI.
        if (!(Test-Path "$outDir/run.trx") -or !(Test-Path "$outDir/execute.json") -or
            !(Get-Content "$outDir/execute.json" -Raw | ConvertFrom-Json).exitCode) { throw }
    }
}

if ($Suite -in 'Core','Extensions','Upgrade','Orm','Backups','RabbitMQ') {
    $servicesNeeded = switch ($Suite) {
        'RabbitMQ' { 'RabbitMQ' }
        'Backups' { 'Redis' }
        'Orm' { 'Orm' }
        default { 'Data' }
    }
    & "$PSScriptRoot/with-test-services.ps1" -Purpose $Suite.ToLowerInvariant() -ResultsDirectory "$outDir/services" -Services $servicesNeeded -Run {
        param($services)
        if ($Suite -eq 'RabbitMQ') { Invoke-ServerTests; return }
        $mongo = "mongodb://127.0.0.1:$($services.MongoPort)"
        if ($Suite -eq 'Backups') {
            # The fixture starts a standalone mongod with test commands for failure injection.
            $env:GEEX_BACKUP_TEST_REDIS_PORT = $services.RedisPort
            $env:GEEX_BACKUP_TEST_REDIS_RUN_ID = $services.RedisRunId
            Invoke-ServerTests
            return
        }
        if ($Suite -eq 'Orm') {
            $env:GEEX_ORM_TEST_MONGO = "$mongo/geex_orm_test?replicaSet=rs0&appName=geex-orm-$($services.MongoProcessId)"
            Invoke-ServerTests
            return
        }

        if ($Suite -eq 'Upgrade') {
            $env:GEEX_UPGRADE_TEST_MONGO_PORT = $services.MongoPort
            $env:GEEX_UPGRADE_TEST_REDIS_PORT = $services.RedisPort
            $env:GEEX_UPGRADE_TEST_EVIDENCE = "$outDir/upgrade"
            Invoke-ServerTests
            return
        }

        # The default fixture drops the configured database, flushes Redis and deletes its blob directory.
        foreach ($name in 'appsettings.json','appsettings.Test.json') {
            $cfg = Get-Content "$artifacts/bin/Geex.Tests/release/$name" -Raw | ConvertFrom-Json
            if ($cfg.GeexCoreModuleOptions.Redis.Hosts.Count -ne 1) { throw "Check Redis overrides in $name." }
        }
        $env:ASPNETCORE_ENVIRONMENT = $env:DOTNET_ENVIRONMENT = 'Test'
        $env:ASPNETCORE_TEST_CONTENTROOT_GEEX_TESTS = $env:ASPNETCORE_CONTENTROOT = $env:DOTNET_CONTENTROOT = "$modules/Geex.Tests"
        $env:GeexCoreModuleOptions__ConnectionString = "$mongo/geex_default_test?replicaSet=rs0"
        $env:GeexCoreModuleOptions__Redis__Hosts__0__Host = '127.0.0.1'
        $env:GeexCoreModuleOptions__Redis__Hosts__0__Port = $services.RedisPort
        $env:GeexCoreModuleOptions__Redis__Database = '2'
        $env:GeexCoreModuleOptions__Redis__Password = ''
        $env:GeexCoreModuleOptions__Redis__AllowAdmin = 'true'
        $env:BlobStorageModuleOptions__FileSystemStoragePath = "$outDir/files"
        $env:BlobStorageModuleOptions__CacheStoragePath = "$outDir/cache"
        $env:GEEX_APPROVAL_TEST_MONGO = "$mongo/geex_approval_test?replicaSet=rs0"
        $env:GEEX_APPROVAL_TEST_REDIS_PORT = $services.RedisPort
        $env:GEEX_APPROVAL_TEST_REDIS_DATABASE = '3'
        $env:PP_BACKEND_EVIDENCE = "$outDir/api"
        $env:PIMS_AF_EVIDENCE = $outDir
        $env:GEEX_FAVORITES_TEST_EVIDENCE = $outDir
        $env:GEEX_APPROVAL_TEST_EVIDENCE = "$outDir/approval"
        $env:GEEX_ROLE_SCHEMA = "$outDir/roles.graphql"
        Invoke-ServerTests
    }
} else {
    Invoke-ServerTests
}

& "$PSScriptRoot/check-server-results.ps1" -ResultsDirectory $outDir
if ($Suite -eq 'Extensions' -and !(Test-Path "$outDir/schema.graphql" -PathType Leaf)) { throw 'Missing extension schema.' }
