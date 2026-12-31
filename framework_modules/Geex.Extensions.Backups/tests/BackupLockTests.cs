using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using Geex.Extensions.Backups.Core;
using Geex.Extensions.Backups.Core.Entities;
using Geex.Extensions.Backups.Core.Jobs;
using Geex.Extensions.Backups.Gql;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Geex.Extensions.Backups.Tests;

[Collection("Backups")]
public class BackupLockTests(BackupFixture fixture, ITestOutputHelper output)
{
    private IDatabase Redis => fixture.Services.GetRequiredService<IRedisDatabase>().Database;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ExpirationAcknowledgesCommittedCleanupWhenReleaseTimesOut(int timeouts)
    {
        using var services = WithReleaseTimeouts(timeouts);
        using var scope = services.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var backup = new Backup(work, BackupIntegrationTests.NextSlot());
        await work.SaveChanges();
        Assert.Equal(BackupStatus.Succeeded, backup.Status);
        var file = backup.File!.GetFilePath();
        Assert.True(File.Exists(file));
        var mutation = new BackupMutation(work, new BackupsExecution(services));
        try
        {
            bool? result = null;
            var error = await Record.ExceptionAsync(async () =>
            {
                result = await mutation.ExpireBackup(backup.Id, CancellationToken.None);
            });
            var stored = await DB.Collection<Backup>().Find(x => x.Id == backup.Id).SingleAsync();
            var release = (ResultOverrideProxy)(object)services.GetRequiredService<IRedisDatabase>().Database;
            output.WriteLine(JsonSerializer.Serialize(new
            {
                backup.Id, before = backup.Status.ToString(), after = stored.Status.ToString(), stored.BlobObjectId,
                fileExists = File.Exists(file), result, error = error?.GetType().Name, release.Calls, timeouts
            }));
            Assert.Equal(BackupStatus.Expired, stored.Status);
            Assert.Null(stored.BlobObjectId);
            Assert.False(File.Exists(file));
            Assert.Null(error);
            Assert.True(result);
            Assert.Equal(2, release.Calls);
            await using var next = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None);
            if (timeouts == 1) Assert.NotNull(next);
            else Assert.Null(next);
        }
        finally
        {
            await using var recovery = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None, force: true);
            Assert.NotNull(recovery);
        }
        Assert.False(await Redis.KeyExistsAsync(BackupLock.Key));
    }

    [Fact]
    public async Task ReleaseTimeoutDoesNotMaskTheExpirationFailure()
    {
        using var services = WithReleaseTimeouts(1);
        using var scope = services.CreateScope();
        var mutation = new BackupMutation(scope.ServiceProvider.GetRequiredService<IUnitOfWork>(), new BackupsExecution(services));
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mutation.ExpireBackup(ObjectId.GenerateNewId().ToString(), CancellationToken.None));
            Assert.Equal("Backup not found.", error.Message);
            Assert.False(await Redis.KeyExistsAsync(BackupLock.Key));
        }
        finally
        {
            await using var recovery = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None, force: true);
        }
    }

    private ServiceProvider WithReleaseTimeouts(int count)
    {
        var database = OverrideResult(Redis, nameof(IDatabase.LockReleaseAsync),
            Task.FromException<bool>(new RedisTimeoutException("UNWATCH timed out", CommandStatus.Sent)));
        ((ResultOverrideProxy)(object)database).Limit = count;
        return fixture.CreateServices(OverrideResult(fixture.Services.GetRequiredService<IRedisDatabase>(), "get_Database", database));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForceReplacesTheCurrentLockAndOlderExecutorsCannotReleaseIt(bool olderFinishesFirst)
    {
        await using var first = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None);
        Assert.NotNull(first);
        await using var second = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None, force: true);
        Assert.NotNull(second);
        await using var third = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None, force: true);
        Assert.NotNull(third);
        await WaitUntil(() => first.Token.IsCancellationRequested && second.Token.IsCancellationRequested);
        Assert.False(third.Token.IsCancellationRequested);
        Assert.Equal(RedisType.String, await Redis.KeyTypeAsync(BackupLock.Key));
        var latest = await Redis.StringGetAsync(BackupLock.Key);
        Assert.Null(await Redis.KeyTimeToLiveAsync(BackupLock.Key));
        if (olderFinishesFirst)
        {
            await first.DisposeAsync();
            await second.DisposeAsync();
            Assert.Equal(latest, await Redis.StringGetAsync(BackupLock.Key));
            Assert.Null(await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None));
        }
        await third.DisposeAsync();
        Assert.False(await Redis.KeyExistsAsync(BackupLock.Key));
        await using var next = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None);
        Assert.NotNull(next);
        var current = await Redis.StringGetAsync(BackupLock.Key);
        await first.DisposeAsync();
        await second.DisposeAsync();
        Assert.Equal(current, await Redis.StringGetAsync(BackupLock.Key));
        Assert.Null(await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None));
    }

    [Fact]
    public async Task ForceReplacesAnUnresponsiveExecutorAndReleasesForOrdinaryWork()
    {
        var stale = Guid.NewGuid().ToString("N");
        await Redis.StringSetAsync(BackupLock.Key, stale);
        try
        {
            Assert.Null(await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None));
            await using (var forced = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None, force: true))
            {
                Assert.NotNull(forced);
                Assert.NotEqual((RedisValue)stale, await Redis.StringGetAsync(BackupLock.Key));
                Assert.Null(await Redis.KeyTimeToLiveAsync(BackupLock.Key));
            }
            Assert.False(await Redis.KeyExistsAsync(BackupLock.Key));
            await using var next = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None);
            Assert.NotNull(next);
        }
        finally { await Redis.LockReleaseAsync(BackupLock.Key, stale); }
    }

    [Fact]
    public async Task RedisFailureRejectsBackupBeforeCreatingARecord()
    {
        var count = await DB.Collection<Backup>().CountDocumentsAsync(FilterDefinition<Backup>.Empty);
        Assert.False(await Redis.KeyExistsAsync(BackupLock.Key));
        await Redis.HashSetAsync(BackupLock.Key, "invalid-lock-type", "test");
        var execution = new BackupsExecution(fixture.Services);
        try
        {
            await Assert.ThrowsAsync<RedisServerException>(() => execution.TryStartManualWithIdAsync(force: true));
            Assert.Equal(count, await DB.Collection<Backup>().CountDocumentsAsync(FilterDefinition<Backup>.Empty));
        }
        finally
        {
            await execution.StopAsync(CancellationToken.None);
            await Redis.KeyDeleteAsync(BackupLock.Key);
        }
    }

    [Fact]
    public async Task CancellationPublicationTimeoutDoesNotAbortLockReplacement()
    {
        await using var previous = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None);
        Assert.NotNull(previous);
        var oldValue = await Redis.StringGetAsync(BackupLock.Key);
        var sender = OverrideResult(Redis.Multiplexer.GetSubscriber(), nameof(ISubscriber.PublishAsync),
            Task.FromException<long>(new RedisTimeoutException("Cancellation publish timed out", CommandStatus.Sent)));
        var connection = OverrideResult(Redis.Multiplexer, nameof(IConnectionMultiplexer.GetSubscriber), sender);
        var database = OverrideResult(Redis, "get_Multiplexer", connection);
        var cache = OverrideResult(fixture.Services.GetRequiredService<IRedisDatabase>(), "get_Database", database);
        using var services = new ServiceCollection().AddSingleton(cache).BuildServiceProvider();
        await using (var forced = await BackupLock.AcquireAsync(services, CancellationToken.None, force: true))
        {
            Assert.NotNull(forced);
            Assert.Equal(1, ((ResultOverrideProxy)(object)sender).Calls);
            Assert.False(previous.Token.IsCancellationRequested);
            Assert.NotEqual(oldValue, await Redis.StringGetAsync(BackupLock.Key));
        }
        await using var next = await BackupLock.AcquireAsync(fixture.Services, CancellationToken.None);
        Assert.NotNull(next);
    }

    [Fact]
    public async Task FailedCancellationPublicationAllowsForcedAndLaterOrdinaryBackups()
    {
        using var services = fixture.CreateServices(fixture.Services.GetRequiredService<IRedisClient>().Db0);
        var core = services.GetRequiredService<GeexCoreModuleOptions>();
        var original = core.ConnectionString;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var control = await fixture.ConnectRedisControlAsync();
        var server = control.GetServer("127.0.0.1", fixture.RedisPort);
        var observer = control.GetDatabase(0);
        Assert.NotEqual(Redis.Database, observer.Database);
        Assert.False(await observer.KeyExistsAsync(BackupLock.Key));
        var execution = new BackupsExecution(services);
        Exception? releaseFailure = null;
        Process? child = null;
        var publishDenied = false;
        try
        {
            core.ConnectionString = $"mongodb://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{fixture.DatabaseName}";
            var previousId = await execution.TryStartManualWithIdAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(previousId);
            child = await FindMongodump(previousId);
            Assert.True(await observer.KeyExistsAsync(BackupLock.Key));
            core.ConnectionString = original;
            await fixture.VerifyRedisInstanceAsync(server);
            await server.ExecuteAsync("ACL", "SETUSER", "default", "-publish");
            publishDenied = true;
            var publishError = await Assert.ThrowsAsync<RedisServerException>(() => control.GetSubscriber()
                .PublishAsync(RedisChannel.Literal("backup-test-cancellation-denied"), "cancel"));
            Assert.Contains("NOPERM", publishError.Message);
            var forcedId = await execution.TryStartManualWithIdAsync(force: true).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(forcedId);
            await WaitUntil(async () => !await observer.KeyExistsAsync(BackupLock.Key));
            Assert.Equal(BackupStatus.Succeeded, (await DB.Collection<Backup>().Find(x => x.Id == forcedId).SingleAsync()).Status);
            Assert.False(child.HasExited);
            var manualId = await execution.TryStartManualWithIdAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(manualId);
            await WaitUntil(async () => !await observer.KeyExistsAsync(BackupLock.Key));
            Assert.Equal(BackupStatus.Succeeded, (await DB.Collection<Backup>().Find(x => x.Id == manualId).SingleAsync()).Status);
            var slot = BackupIntegrationTests.NextSlot();
            await execution.RunScheduledAsync(slot, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
            var scheduled = await DB.Collection<Backup>().Find(x => x.ScheduledAt == slot).SingleAsync();
            Assert.Equal(BackupStatus.Succeeded, scheduled.Status);
            Assert.False(child.HasExited);
            Assert.Equal(BackupStatus.Running, (await DB.Collection<Backup>().Find(x => x.Id == previousId).SingleAsync()).Status);
            var evidence = Environment.GetEnvironmentVariable("GEEX_BACKUP_TEST_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                Directory.CreateDirectory(Path.Combine(evidence, "cases"));
                await File.WriteAllTextAsync(Path.Combine(evidence, "cases", "forced-backup-with-failed-cancellation.json"),
                    JsonSerializer.Serialize(new { observations = new[] { new {
                        previousBackup = previousId, previousStatus = "Running", previousMongodumpAlive = true,
                        forcedBackup = forcedId, manualBackup = manualId, scheduledBackup = scheduled.Id,
                        newBackupsStatus = "Succeeded", cancellationPublishDenied = true
                    } } }));
            }
        }
        finally
        {
            core.ConnectionString = original;
            try
            {
                if (publishDenied)
                {
                    await fixture.VerifyRedisInstanceAsync(server);
                    await server.ExecuteAsync("ACL", "SETUSER", "default", "+publish");
                }
            }
            finally
            {
                child?.Dispose();
                await execution.StopAsync(CancellationToken.None);
                // Preserve the original scenario failure if the post-stop check also fails.
                releaseFailure = await Record.ExceptionAsync(async () =>
                    Assert.False(await observer.KeyExistsAsync(BackupLock.Key)));
                if (releaseFailure != null) output.WriteLine(releaseFailure.ToString());
            }
        }
        Assert.Null(releaseFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForcedBackupCancelsThePreviousMongodumpAndCompletes(bool sameInstance)
    {
        var core = fixture.Services.GetRequiredService<GeexCoreModuleOptions>();
        var original = core.ConnectionString;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        core.ConnectionString = $"mongodb://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{fixture.DatabaseName}";
        var first = new BackupsExecution(fixture.Services);
        var second = sameInstance ? first : new BackupsExecution(fixture.Services);
        Process? child = null;
        try
        {
            var previousId = await first.TryStartManualWithIdAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(previousId);
            child = await FindMongodump(previousId);
            core.ConnectionString = original;
            var nextId = await second.TryStartManualWithIdAsync(force: true).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(nextId);
            await WaitUntil(async () => (await DB.Collection<Backup>().Find(x => x.Id == nextId).SingleAsync()).Status == BackupStatus.Succeeded);
            await first.StopAsync(CancellationToken.None);
            await second.StopAsync(CancellationToken.None);
            Assert.True(child.HasExited);
            var previous = await DB.Collection<Backup>().Find(x => x.Id == previousId).SingleAsync();
            Assert.Equal(BackupStatus.Cancelled, previous.Status);
            Assert.Null(previous.BlobObjectId);
            Assert.False(Directory.Exists(Path.Combine(fixture.Options.WorkingDirectory, previousId)));
            Assert.False(await Redis.KeyExistsAsync(BackupLock.Key));
        }
        finally
        {
            core.ConnectionString = original;
            await first.StopAsync(CancellationToken.None);
            await second.StopAsync(CancellationToken.None);
            child?.Dispose();
        }
    }

    [Fact]
    public async Task IndependentProcessesAndDatabasesShareTheLockAndForceCancellation()
    {
        var workerRedis = Redis.Multiplexer.GetDatabase(BackupWorker.RedisDatabase);
        var lockHeldBefore = await workerRedis.KeyExistsAsync(BackupLock.Key);
        Assert.False(lockHeldBefore);
        var root = Path.Combine(fixture.Root, "workers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var firstFile = Path.Combine(root, "first.json");
        using var first = StartWorker(firstFile, fixture.Uri, "normal", ((IPEndPoint)listener.LocalEndpoint).Port);
        var firstOutput = first.StandardOutput.ReadToEndAsync();
        var firstError = first.StandardError.ReadToEndAsync();
        Process? child = null;
        try
        {
            await WaitUntil(() => File.Exists(firstFile) || first.HasExited);
            Assert.True(File.Exists(firstFile), first.HasExited ? await firstError : "Worker did not start.");
            var firstId = JsonDocument.Parse(await File.ReadAllTextAsync(firstFile)).RootElement.GetProperty("id").GetString();
            Assert.NotNull(firstId);
            child = await FindMongodump(firstId);
            var otherUri = new MongoUrlBuilder(fixture.Uri) { DatabaseName = fixture.AllocateDatabaseName("lock_other") }.ToString();
            var busy = await RunWorker(Path.Combine(root, "busy.json"), otherUri, "normal");
            Assert.Equal(JsonValueKind.Null, busy.GetProperty("id").ValueKind);
            var forced = await RunWorker(Path.Combine(root, "forced.json"), fixture.Uri, "force");
            Assert.True(forced.GetProperty("status").GetString() == "Succeeded", forced.GetRawText());
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(first.ExitCode == 0, await firstOutput + await firstError);
            Assert.True(child.HasExited);
            var previous = JsonDocument.Parse(await File.ReadAllTextAsync(firstFile + ".done")).RootElement;
            Assert.Equal("Cancelled", previous.GetProperty("status").GetString());
            var lockHeldAfter = await workerRedis.KeyExistsAsync(BackupLock.Key);
            Assert.False(lockHeldAfter);
            var evidence = Environment.GetEnvironmentVariable("GEEX_BACKUP_TEST_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                Directory.CreateDirectory(Path.Combine(evidence, "cases"));
                await File.WriteAllTextAsync(Path.Combine(evidence, "cases", "global-backup-processes.json"), JsonSerializer.Serialize(new
                {
                    testCase = nameof(IndependentProcessesAndDatabasesShareTheLockAndForceCancellation),
                    observations = new[] { new {
                        redisDatabase = workerRedis.Database, lockHeldBefore, lockReleased = !lockHeldAfter,
                        firstProcess = first.Id, previousBackup = firstId, previousStatus = previous.GetProperty("status").GetString(),
                        forcedBackup = forced.GetProperty("id").GetString(), forcedStatus = forced.GetProperty("status").GetString(),
                        otherDatabaseRejected = true, previousMongodumpExited = child.HasExited
                    } }
                }));
            }
        }
        finally
        {
            if (!first.HasExited) { first.Kill(true); await first.WaitForExitAsync(); }
            child?.Dispose();
        }
    }

    private static T OverrideResult<T>(T target, string method, object result) where T : class
    {
        var proxy = DispatchProxy.Create<T, ResultOverrideProxy>();
        var settings = (ResultOverrideProxy)(object)proxy;
        settings.Target = target;
        settings.Method = method;
        settings.Result = result;
        return proxy;
    }

    public class ResultOverrideProxy : DispatchProxy
    {
        public object Target = null!;
        public string Method = "";
        public object Result = null!;
        public int Calls;
        public int Limit = int.MaxValue;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != Method || ++Calls > Limit) return targetMethod.Invoke(Target, args);
            return Result;
        }
    }

    private Process StartWorker(string result, string uri, string mode, int blockedExportPort = 0)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { typeof(RedisWorker).Assembly.Location, "backup", fixture.RedisPort.ToString(), result, uri, mode, blockedExportPort.ToString() })
            info.ArgumentList.Add(argument);
        return Process.Start(info)!;
    }

    private async Task<JsonElement> RunWorker(string result, string uri, string mode)
    {
        using var process = StartWorker(result, uri, mode);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(process.ExitCode == 0, await output + await error);
            return JsonDocument.Parse(await File.ReadAllTextAsync(result + ".done")).RootElement.Clone();
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }

    private static async Task<Process> FindMongodump(string backupId)
    {
        Process? found = null;
        var archive = $"backup-{ObjectId.Parse(backupId)}.archive.gz";
        await WaitUntil(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                using var search = new ManagementObjectSearcher(
                    $"SELECT ProcessId FROM Win32_Process WHERE Name = 'mongodump.exe' AND CommandLine LIKE '%{archive}%'");
                using var results = search.Get();
                foreach (ManagementBaseObject result in results)
                {
                    using (result) found = Process.GetProcessById((int)(uint)result["ProcessId"]);
                    return true;
                }
                return false;
            }
            foreach (var process in Process.GetProcessesByName("mongodump"))
            {
                try
                {
                    if (File.ReadAllText($"/proc/{process.Id}/cmdline").Contains(archive, StringComparison.Ordinal))
                    { found = process; return true; }
                }
                catch (IOException) { }
                process.Dispose();
            }
            return false;
        });
        return found!;
    }

    private static Task WaitUntil(Func<bool> condition) => WaitUntil(() => Task.FromResult(condition()));
    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!await condition()) await Task.Delay(20, deadline.Token);
    }
}
