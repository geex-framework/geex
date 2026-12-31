using System.Security.Cryptography;
using Geex.Extensions.BlobStorage.Core;
using Geex.Extensions.BlobStorage.Core.Entities;
using MongoDB.Bson;
using Geex.Extensions.BlobStorage.Core.Handlers;
using Geex.Extensions.BlobStorage.Requests;
using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Driver;
using MongoDB.Entities;
using Xunit;

namespace Geex.Extensions.BlobStorage.Tests;

[Collection("BlobStorage")]
public class BlobUploadTests(BlobFixture fixture)
{
    private static byte[] Bytes() => Guid.NewGuid().ToByteArray();
    private static string Name() => Guid.NewGuid().ToString("N") + ".txt";
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(MD5.HashData(bytes));

    private async Task<BlobObject> Upload(string name, byte[] bytes, string storage = "FileSystem",
        string? mime = null, bool includeChecksum = true)
    {
        using var work = new GeexDbContext(fixture.Services);
        var blob = (BlobObject)await new BlobObjectHandler(work).Handle(new CreateBlobObjectRequest
        {
            File = new StreamFile(name, () => new MemoryStream(bytes), bytes.Length, mime),
            StorageType = BlobStorageType.FromValue(storage), Md5 = includeChecksum ? Hash(bytes) : null
        }, CancellationToken.None);
        await work.SaveChanges();
        return blob;
    }

    private async Task<byte[]> Read(BlobObject blob)
    {
        using var work = new GeexDbContext(fixture.Services);
        work.Attach(blob);
        await using var source = await blob.StreamFromStorage();
        using var result = new MemoryStream();
        await source.CopyToAsync(result);
        return result.ToArray();
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task OrdinaryCreateReturnsNewIdsEvenForIdenticalAttachments(string storage)
    {
        var bytes = Bytes();
        var name = Name();
        var first = await Upload(name, bytes, storage, " TEXT/PLAIN ");
        var second = await Upload(name, bytes, storage, "text/plain");
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("text/plain", first.MimeType);
        Assert.Equal(first.Md5, second.Md5);
        Assert.Equal(bytes, await Read(second));
        Assert.Equal(2, await DB.Collection<BlobObject>().CountDocumentsAsync(x => x.FileName == name));
        if (storage == "Db")
            Assert.Equal(1, await DB.Collection<DbFile>().CountDocumentsAsync(x => x.Md5 == Hash(bytes)));
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task UploadWithoutClientChecksumStillComputesAndStoresContent(string storage)
    {
        var bytes = Bytes();
        var blob = await Upload(Name(), bytes, storage, includeChecksum: false);
        Assert.Equal(Hash(bytes), blob.Md5);
        Assert.Equal(bytes.Length, blob.FileSize);
        Assert.Equal("text/plain", blob.MimeType);
        Assert.Equal(bytes, await Read(blob));
        var persisted = await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).SingleAsync();
        Assert.Equal(Hash(bytes), persisted.Md5);
        Assert.NotEqual(DateTimeOffset.MinValue, persisted.CreatedOn);
    }

    [Fact]
    public async Task CommittingDuringLastFileReferenceCheckPreservesThePublishedUpload()
    {
        var bytes = Bytes();
        var first = await Upload(Name(), bytes, includeChecksum: false);
        using var writer = new GeexDbContext(fixture.Services);
        var second = await new BlobObjectHandler(writer).Handle(new CreateBlobObjectRequest
        {
            File = new StreamFile(Name(), () => new MemoryStream(bytes), bytes.Length, "text/plain"),
            StorageType = BlobStorageType.FileSystem
        }, CancellationToken.None);
        var pending = await DB.Collection<BlobObject>().Find(x => x.Id == second.Id).SingleAsync();
        Assert.True(pending.UploadPending);
        Assert.Null(pending.Md5);

        using var deleting = new GeexDbContext(fixture.Services);
        await deleting.Attach(first).DeleteAsync();
        var check = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.CommandStarting = e =>
        {
            if (e.CommandName == "find" && e.Command["find"] == "BlobUploadLease" && check.TrySetResult())
                committed.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        };
        var deletion = Task.Run(() => deleting.SaveChanges());
        try
        {
            await check.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await writer.SaveChanges();
        }
        finally
        {
            committed.TrySetResult();
            fixture.CommandStarting = null;
            await deletion;
        }
        await first.FileCleanup!;
        var published = await DB.Collection<BlobObject>().Find(x => x.Id == second.Id && x.UploadPending != true).SingleAsync();
        Assert.Equal(bytes, await Read(published));
    }

    [Fact]
    public async Task ReuseAfterTheLastReferenceCheckProtectsDbContentFromRemoval()
    {
        var bytes = Bytes();
        var first = await Upload(Name(), bytes, "Db");
        using var deleting = new GeexDbContext(fixture.Services);
        await deleting.Attach(first).DeleteAsync();
        var removal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finished = new ManualResetEventSlim();
        fixture.CommandStarting = e =>
        {
            if (e.CommandName is "delete" or "update" && e.Command[e.CommandName] == DB.CollectionName<DbFile>() &&
                removal.TrySetResult() && !finished.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Concurrent upload did not finish.");
        };
        var deletion = Task.Run(() => deleting.SaveChanges());
        BlobObject second;
        try
        {
            await removal.Task.WaitAsync(TimeSpan.FromSeconds(15));
            second = await Upload(Name(), bytes, "Db");
        }
        finally
        {
            finished.Set();
            fixture.CommandStarting = null;
            await deletion;
        }
        Assert.Equal(bytes, await Read(second));
    }

    [Fact]
    public async Task IncompleteLegacyDbFileIsSkippedDuringUploadAndDownload()
    {
        var bytes = Bytes();
        using var work = new GeexDbContext(fixture.Services);
        var failed = work.Attach(new DbFile(Hash(bytes)));
        await failed.SaveAsync();
        var blob = await Upload(Name(), bytes, "Db");
        Assert.Equal(bytes, await Read(blob));
        Assert.Equal(2, await DB.Collection<DbFile>().CountDocumentsAsync(x => x.Md5 == Hash(bytes)));
    }

    [Theory]
    [InlineData("retire", false)]
    [InlineData("retire", true)]
    [InlineData("row", false)]
    [InlineData("chunks", false)]
    [InlineData("chunks", true)]
    public async Task RecoveryAfterCommittedDbDeleteRechecksReferencesAndCompletesInterruptedCascade(string failure, bool reuse)
    {
        var bytes = Bytes();
        var blob = await Upload(Name(), bytes, "Db");
        var files = DB.Collection<DbFile>();
        var file = await files.Find(x => x.Md5 == blob.Md5).SingleAsync();
        var chunks = files.Database.GetCollection<BsonDocument>("[BINARY_CHUNKS]");
        var byFile = new BsonDocument("FileId", ObjectId.Parse(file.Id));
        Assert.True(await chunks.Find(byFile).AnyAsync());
        var failed = false;
        using (var deleting = new GeexDbContext(fixture.Services))
        {
            await deleting.DeleteAsync<BlobObject>([blob.Id]);
            fixture.CommandStarting = command =>
            {
                var operation = failure == "retire" ? "update" : "delete";
                var target = failure == "chunks" ? "[BINARY_CHUNKS]" : DB.CollectionName<DbFile>();
                if (command.CommandName == operation && command.Command[operation] == target)
                {
                    failed = true;
                    throw new IOException("Content cleanup interrupted");
                }
            };
            try { await deleting.SaveChanges(); }
            finally { fixture.CommandStarting = null; }
        }
        Assert.True(failed);
        Assert.False(await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).AnyAsync());
        Assert.True(await chunks.Find(byFile).AnyAsync());
        using var recovery = new GeexDbContext(fixture.Services);
        var jobs = DbContentCleanup.Collection(recovery);
        Assert.True(await jobs.Find(x => x.BlobId == blob.Id).AnyAsync());
        var next = reuse ? await Upload(Name(), bytes, "Db") : null;
        using var other = new GeexDbContext(fixture.Services);
        await Task.WhenAll(UploadRecovery.RecoverAsync(recovery, default), UploadRecovery.RecoverAsync(other, default));
        await UploadRecovery.RecoverAsync(recovery, default);
        Assert.False(await jobs.Find(x => x.BlobId == blob.Id).AnyAsync());
        var reused = reuse && failure == "retire";
        Assert.Equal(reused, await files.Find(x => x.Id == file.Id).AnyAsync());
        Assert.Equal(reused, await chunks.Find(byFile).AnyAsync());
        if (next != null) Assert.Equal(bytes, await Read(next));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DbReuseRetainsTheFileIdAcrossInterruptedRollback(bool publish)
    {
        var bytes = Bytes();
        var source = await Upload(Name(), bytes, "Db");
        using var recovery = new GeexDbContext(fixture.Services);
        var files = DB.Collection<DbFile>();
        var file = await files.Find(x => x.Md5 == source.Md5).SingleAsync();
        var chunks = files.Database.GetCollection<BsonDocument>("[BINARY_CHUNKS]");
        var byFile = new BsonDocument("FileId", ObjectId.Parse(file.Id));
        var leases = UploadLease.Collection(recovery);
        BlobObject next;
        var interrupted = false;
        try
        {
            using var writer = new GeexDbContext(fixture.Services);
            next = (BlobObject)await new BlobObjectHandler(writer).Handle(new CreateBlobObjectRequest
            {
                File = new StreamFile(Name(), () => new MemoryStream(bytes), bytes.Length, "text/plain"),
                StorageType = BlobStorageType.Db, Md5 = source.Md5
            }, CancellationToken.None);
            Assert.True(await leases.Find(x => x.Id == next.Id && x.Md5 == source.Md5).AnyAsync());
            Assert.Equal(1, await files.CountDocumentsAsync(x => x.Md5 == source.Md5));
            using var deleting = new GeexDbContext(fixture.Services);
            await deleting.DeleteAsync<BlobObject>([source.Id]);
            await deleting.SaveChanges();
            Assert.True(await files.Find(x => x.Id == file.Id).AnyAsync());
            fixture.CommandStarting = command =>
            {
                if (command.CommandName == "delete" && command.Command["delete"] == "[BINARY_CHUNKS]")
                {
                    interrupted = true;
                    throw new IOException("Interrupted after retiring reused content.");
                }
            };
            if (publish) await writer.SaveChanges();
        }
        finally { fixture.CommandStarting = null; }
        Assert.Equal(!publish, interrupted);
        Assert.Equal(publish, await files.Find(x => x.Id == file.Id).AnyAsync());
        Assert.True(await chunks.Find(byFile).AnyAsync());
        await leases.UpdateOneAsync(x => x.Id == next.Id,
            Builders<UploadLease>.Update.Set(x => x.Until, DateTime.UtcNow.AddSeconds(-1)));
        await UploadRecovery.RecoverAsync(recovery, default);
        Assert.False(await leases.Find(x => x.Id == next.Id).AnyAsync());
        Assert.Equal(publish, await chunks.Find(byFile).AnyAsync());
        if (publish) Assert.Equal(bytes, await Read(next));
    }

    [Fact]
    public async Task UnavailableCleanupQueueDoesNotBlockExpiredUploadRecovery()
    {
        using var recovery = new GeexDbContext(fixture.Services);
        var leases = UploadLease.Collection(recovery);
        var upload = new UploadLease
        {
            Id = ObjectId.GenerateNewId().ToString(), Storage = BlobStorageType.Cache.Value,
            Until = DateTime.UtcNow.AddMinutes(-1)
        };
        var path = CacheFiles.Stage(recovery, upload.Id);
        await File.WriteAllBytesAsync(path, Bytes());
        await leases.InsertOneAsync(upload);
        var interrupted = false;
        fixture.CommandStarting = command =>
        {
            if (command.CommandName == "find" && command.Command["find"] == "BlobDbCleanup")
            {
                interrupted = true;
                throw new IOException("Could not read cleanup queue.");
            }
        };
        try { await UploadRecovery.RecoverAsync(recovery, default); }
        finally { fixture.CommandStarting = null; }
        Assert.True(interrupted);
        Assert.False(File.Exists(path));
        Assert.False(await leases.Find(x => x.Id == upload.Id).AnyAsync());
    }

    [Fact]
    public async Task StandaloneRecoveryDuringDeletionDoesNotTakeTheCommitCallbacksClaim()
    {
        var blob = await Upload(Name(), Bytes(), "Db");
        using var recovery = new GeexDbContext(fixture.Services);
        using var deletion = new GeexDbContext(fixture.Services);
        await deletion.DeleteAsync<BlobObject>([blob.Id]);
        await UploadRecovery.RecoverAsync(recovery, default);
        Assert.True(await DB.Collection<DbFile>().Find(x => x.Md5 == blob.Md5).AnyAsync());
        await deletion.SaveChanges();
        Assert.False(await DB.Collection<DbFile>().Find(x => x.Md5 == blob.Md5).AnyAsync());
        Assert.False(await DbContentCleanup.Collection(recovery).Find(x => x.BlobId == blob.Id).AnyAsync());
    }

    [Fact]
    public async Task StandaloneRecoveryDoesNotRemoveContentWhileDeletionIsUncommitted()
    {
        var bytes = Bytes();
        var original = await Upload(Name(), bytes, "Db");
        using var recovery = new GeexDbContext(fixture.Services);
        var jobs = DbContentCleanup.Collection(recovery);
        using (var deletion = new GeexDbContext(fixture.Services))
        {
            await deletion.DeleteAsync<BlobObject>([original.Id]);
            Assert.True(await jobs.Find(x => x.BlobId == original.Id).AnyAsync());
            await UploadRecovery.RecoverAsync(recovery, default);
            Assert.Equal(bytes, await Read(original));
        }
        Assert.False(await jobs.Find(x => x.BlobId == original.Id).AnyAsync());
        Assert.Equal(bytes, await Read(original));
    }

    [Fact]
    public async Task RecoveryOfTemporaryZipUsesPersistedExpiryAfterMetadataRemoval()
    {
        var bytes = Bytes();
        var blob = await Upload("sample.zip", bytes, "Cache");
        var path = Directory.EnumerateFiles(fixture.CacheDirectory, blob.Id + ".*", SearchOption.AllDirectories).Single();
        var foreign = Path.Combine(fixture.CacheDirectory, Path.GetFileName(path));
        await File.WriteAllBytesAsync(foreign, bytes);
        try
        {
            using var restarted = new GeexDbContext(fixture.Services);
            fixture.Clock.Now = blob.ExpireAt!.Value.AddMinutes(-1);
            await UploadRecovery.RecoverAsync(restarted, default);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(bytes, await Read(blob));
            await restarted.Collection<BlobObject>().DeleteOneAsync(x => x.Id == blob.Id);
            fixture.Clock.Now = blob.ExpireAt!.Value.AddMinutes(1);
            await UploadRecovery.RecoverAsync(restarted, default);
            Assert.False(File.Exists(path));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(foreign));
        }
        finally
        {
            fixture.Clock.Now = null;
            File.Delete(path);
            File.Delete(foreign);
        }
    }

    [Fact]
    public async Task CacheUploadsKeepIndependentFiveMinuteLifetimes()
    {
        var bytes = Bytes();
        var name = Name();
        var started = DateTimeOffset.Now;
        var first = await Upload(name, bytes, "Cache");
        var second = await Upload(name, bytes, "Cache");
        try
        {
            Assert.NotEqual(first.Id, second.Id);
            Assert.InRange(first.ExpireAt!.Value, started.AddMinutes(5), DateTimeOffset.Now.AddMinutes(5));
            Assert.InRange(second.ExpireAt!.Value, started.AddMinutes(5), DateTimeOffset.Now.AddMinutes(5));
            Assert.Equal(bytes, await Read(second));
        }
        finally
        {
            using var cleanup = new GeexDbContext(fixture.Services);
            File.Delete(CacheFiles.Published(cleanup, first.Id, first.ExpireAt!.Value));
            File.Delete(CacheFiles.Published(cleanup, second.Id, second.ExpireAt!.Value));
        }
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task ExplicitDeletionDeletesTheSharedBlobResource(string storage)
    {
        var blob = await Upload(Name(), Bytes(), storage);
        using var work = new GeexDbContext(fixture.Services);
        var sharedReference = work.Query<BlobObject>().Single(x => x.Id == blob.Id);
        await work.DeleteAsync<BlobObject>([blob.Id]);
        Assert.Equal(1, await DB.Collection<BlobObject>().CountDocumentsAsync(x => x.Id == blob.Id));
        await work.SaveChanges();
        Assert.Equal(0, await DB.Collection<BlobObject>().CountDocumentsAsync(x => x.Id == blob.Id));
        await Assert.ThrowsAnyAsync<Exception>(() => Read(sharedReference));
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task DifferentBlobsRetainSharedContentUntilLastResourceIsDeleted(string storage)
    {
        var bytes = Bytes();
        var first = await Upload(Name(), bytes, storage);
        var second = await Upload(Name(), bytes, storage);
        using var work = new GeexDbContext(fixture.Services);
        await work.Attach(first).DeleteAsync();
        await work.SaveChanges();
        Assert.Equal(bytes, await Read(second));
        await work.Attach(second).DeleteAsync();
        await work.SaveChanges();
        await Assert.ThrowsAnyAsync<Exception>(() => Read(second));
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task DeletingLastBlobOnlyCountsReferencesInTheSameStorage(string storage)
    {
        var bytes = Bytes();
        var first = await Upload(Name(), bytes, storage);
        var other = await Upload(Name(), bytes, storage == "Db" ? "FileSystem" : "Db");
        using var work = new GeexDbContext(fixture.Services);
        await work.Attach(first).DeleteAsync();
        await work.SaveChanges();
        if (storage == "Db")
            Assert.Equal(0, await DB.Collection<DbFile>().CountDocumentsAsync(x => x.Md5 == first.Md5));
        else
            Assert.False(File.Exists(Path.Combine(fixture.BlobDirectory, first.Md5!)));
        Assert.Equal(bytes, await Read(other));
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task RemovingAllReferencesInOneSaveCleansTheContent(string storage)
    {
        var bytes = Bytes();
        var first = await Upload(Name(), bytes, storage);
        var second = await Upload(Name(), bytes, storage);
        using var work = new GeexDbContext(fixture.Services);
        await work.Attach(first).DeleteAsync();
        await work.Attach(second).DeleteAsync();
        Assert.Equal(bytes, await Read(first));
        await work.SaveChanges();
        if (storage == "Db")
            Assert.Equal(0, await DB.Collection<DbFile>().CountDocumentsAsync(x => x.Md5 == first.Md5));
        else
            Assert.False(File.Exists(Path.Combine(fixture.BlobDirectory, first.Md5!)));
    }

    [Fact]
    public async Task DeletingLastDbBlobAlsoCleansIncompleteLegacyFiles()
    {
        var bytes = Bytes();
        using var work = new GeexDbContext(fixture.Services);
        var incomplete = work.Attach(new DbFile(Hash(bytes)));
        await incomplete.SaveAsync();
        var blob = await Upload(Name(), bytes, "Db");
        Assert.Equal(2, await DB.Collection<DbFile>().CountDocumentsAsync(x => x.Md5 == blob.Md5));
        await work.Attach(blob).DeleteAsync();
        await work.SaveChanges();
        Assert.Equal(0, await DB.Collection<DbFile>().CountDocumentsAsync(x => x.Md5 == blob.Md5));
        await Assert.ThrowsAnyAsync<Exception>(() => Read(blob));
    }

    [Fact]
    public async Task CancelledUploadDoesNotOpenTheInputStream()
    {
        using var work = new GeexDbContext(fixture.Services);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BlobObjectHandler(work).Handle(
            new CreateBlobObjectRequest
            {
                File = new StreamFile(Name(), () => throw new InvalidOperationException("Input must not be opened.")),
                StorageType = BlobStorageType.FileSystem
            }, cancellation.Token));
    }

    [Fact]
    public async Task UploadDoesNotCommitOtherBusinessChangesInCaller()
    {
        var existing = await Upload(Name(), Bytes());
        using var work = new GeexDbContext(fixture.Services);
        var tracked = work.Query<BlobObject>().Single(x => x.Id == existing.Id);
        tracked.FileName = "unsaved-business-change.txt";
        var created = (BlobObject)await new BlobObjectHandler(work).Handle(new CreateBlobObjectRequest
        { File = new StreamFile(Name(), () => new MemoryStream(Bytes())), StorageType = BlobStorageType.FileSystem },
            CancellationToken.None);
        await created.WaitForStorageAsync();
        var stored = await DB.Collection<BlobObject>().Find(x => x.Id == existing.Id).SingleAsync();
        Assert.Equal(existing.FileName, stored.FileName);
        Assert.Same(work, ((IEntityBase)created).DbContext);
    }

    [Fact]
    public async Task ConcurrentStreamProcessingKeepsBuffersIndependentAcrossAwaits()
    {
        await Task.WhenAll(Enumerable.Range(1, 8).Select(async value =>
        {
            var bytes = Enumerable.Repeat((byte)value, 150000).ToArray();
            using var source = new MemoryStream(bytes);
            using var destination = new MemoryStream();
            using var hash = MD5.Create();
            var actualHash = await BlobObject.ProcessStreamAsync(source, 65536, hash, async chunk =>
            {
                await Task.Yield();
                await destination.WriteAsync(chunk);
            }, CancellationToken.None);
            Assert.Equal(Hash(bytes), actualHash);
            Assert.Equal(bytes, destination.ToArray());
        }));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DeletingFileDuringDownloadKeepsOnlyReferencedContent(bool shared, bool reupload)
    {
        var bytes = RandomNumberGenerator.GetBytes(128 * 1024);
        var blob = await Upload(Name(), bytes);
        var remaining = shared ? await Upload(Name(), bytes) : null;
        using var reader = new GeexDbContext(fixture.Services);
        var current = reader.Query<BlobObject>().Single(x => x.Id == blob.Id);
        var path = current.GetFilePath();
        using var output = new MemoryStream();
        await using (var download = await current.StreamFromStorage())
        {
            var prefix = new byte[1024];
            await download.ReadExactlyAsync(prefix);
            output.Write(prefix);
            using var deletion = new GeexDbContext(fixture.Services);
            await deletion.DeleteAsync<BlobObject>([blob.Id]);
            await deletion.SaveChanges();
            Assert.False(await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).AnyAsync());

            if (reupload) remaining = await Upload(Name(), bytes);
            await download.CopyToAsync(output);
        }

        Assert.Equal(bytes, output.ToArray());
        var stored = await DB.Collection<BlobObject>().Find(x => x.Md5 == blob.Md5).ToListAsync();
        if (remaining == null)
        {
            Assert.Empty(stored);
        }
        else
        {
            var retained = Assert.Single(stored);
            Assert.Equal(remaining.Id, retained.Id);
            Assert.Equal(bytes, await Read(retained));
            using var cleanup = new GeexDbContext(fixture.Services);
            await cleanup.DeleteAsync<BlobObject>([retained.Id]);
            await cleanup.SaveChanges();
        }
        Assert.False(File.Exists(path));
    }
}
