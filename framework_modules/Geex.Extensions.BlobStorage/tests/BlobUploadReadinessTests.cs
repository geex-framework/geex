using System.Security.Cryptography;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Extensions.BlobStorage.Core.Handlers;
using Geex.Extensions.BlobStorage.Requests;
using Geex.Requests;
using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Driver;
using MongoDB.Entities;
using Xunit;

namespace Geex.Extensions.BlobStorage.Tests;

[Collection("BlobStorage")]
public class BlobUploadReadinessTests(BlobFixture fixture)
{
    private async Task<IBlobObject?> FindVisible(string id)
    {
        using var reader = new GeexDbContext(fixture.Services);
        MediatR.IRequestHandler<QueryRequest<IBlobObject>, IQueryable<IBlobObject>> handler = new BlobObjectHandler(reader);
        var query = await handler.Handle(new QueryRequest<IBlobObject>(x => x.Id == id), CancellationToken.None);
        return query.SingleOrDefault();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCacheDownloadTicketIsOnlyReturnedOnExplicitCreation(bool grant)
    {
        using var work = new GeexDbContext(fixture.Services);
        var bytes = Guid.NewGuid().ToByteArray();
        var file = new StreamFile("generated.zip", () => new MemoryStream(bytes), bytes.Length, "application/zip");
        var request = grant ? CreateBlobObjectRequest.ForTemporaryDownload(file)
            : new CreateBlobObjectRequest { File = file, StorageType = BlobStorageType.Cache };
        var blob = (BlobObject)await new BlobObjectHandler(work).Handle(request, CancellationToken.None);
        try
        {
            await work.SaveChanges();
            var address = $"http://localhost/download?fileId={blob.Id}";
            if (grant) Assert.StartsWith(address + "&ticket=", blob.Url);
            else Assert.Equal(address, blob.Url);

            var reloaded = await FindVisible(blob.Id);
            Assert.NotNull(reloaded);
            Assert.Equal(address, reloaded.Url);
            Assert.True(reloaded.ExpireAt > DateTimeOffset.UtcNow);
        }
        finally
        {
            await blob.WaitForStorageAsync();
            File.Delete(Path.Combine(Path.GetTempPath(), blob.Id));
        }
    }

    private static CreateBlobObjectRequest Request(byte[] bytes, Stream stream, string storage) => new()
    {
        File = new StreamFile(Guid.NewGuid() + ".txt", () => stream, bytes.Length, "text/plain"),
        Md5 = Convert.ToHexStringLower(MD5.HashData(bytes)),
        StorageType = BlobStorageType.FromValue(storage)
    };

    [Fact]
    public async Task CreateRequestReturnsOnlyAfterTheContentMetadataIsAvailable()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        using var work = new GeexDbContext(fixture.Services);
        var stream = new GatedStream(bytes);
        var request = Request(bytes, stream, "FileSystem");
        request.Md5 = null;
        var result = new BlobObjectHandler(work).Handle(request, CancellationToken.None);
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(result.IsCompleted);
        }
        finally { stream.Release.TrySetResult(); }
        var blob = await result;
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(bytes)), blob.Md5);
        Assert.Null(await FindVisible(blob.Id));
        await work.SaveChanges();
        Assert.Equal(blob.Md5, (await FindVisible(blob.Id))?.Md5);
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task PublicQueriesOnlyExposeCompletedAndSavedUploads(string storage)
    {
        var bytes = Guid.NewGuid().ToByteArray();
        using var work = new GeexDbContext(fixture.Services);
        var stream = new GatedStream(bytes);
        var blob = new BlobObject(Request(bytes, stream, storage), work);
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(await FindVisible(blob.Id));
            var pending = await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).SingleAsync();
            Assert.True(pending.UploadPending);
        }
        finally { stream.Release.TrySetResult(); }

        await blob.WaitForStorageAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(await FindVisible(blob.Id));
        await work.SaveChanges();
        Assert.Equal(blob.Id, (await FindVisible(blob.Id))?.Id);
    }

    [Theory]
    [InlineData("Db")]
    [InlineData("FileSystem")]
    public async Task FailedUploadsRemainHiddenFromAttachmentQueries(string storage)
    {
        var bytes = Guid.NewGuid().ToByteArray();
        using var work = new GeexDbContext(fixture.Services);
        var stream = new GatedStream(bytes) { FailRead = true };
        var blob = new BlobObject(Request(bytes, stream, storage), work);
        stream.Release.TrySetResult();
        await Assert.ThrowsAsync<IOException>(() => blob.WaitForStorageAsync());
        Assert.Null(await FindVisible(blob.Id));
        var pending = await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).SingleAsync();
        Assert.True(pending.UploadPending);
        using var cleanup = new GeexDbContext(fixture.Services);
        await cleanup.Attach(pending).DeleteAsync();
        await cleanup.SaveChanges();
        Assert.False(await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).AnyAsync());
    }

    [Theory]
    [InlineData("FileSystem")]
    [InlineData("Db")]
    [InlineData("Cache")]
    public async Task FailedSaveCompensatesThePendingUploadWithoutMaskingTheReadError(string storage)
    {
        var bytes = Guid.NewGuid().ToByteArray();
        using var work = new GeexDbContext(fixture.Services);
        var stream = new GatedStream(bytes) { FailRead = true };
        var blob = new BlobObject(Request(bytes, stream, storage), work);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        stream.Release.TrySetResult();
        var error = await Assert.ThrowsAsync<IOException>(() => work.SaveChanges());
        Assert.Equal("Injected upload failure.", error.Message);
        Assert.False(File.Exists(Path.Combine(fixture.BlobDirectory, blob.Id + ".upload")));
        if (storage == "Cache") Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), blob.Id)));
        Assert.False(await DB.Collection<BlobObject>().Find(x => x.Id == blob.Id).AnyAsync());
    }

    [Fact]
    public async Task CancellationDuringCacheUploadStopsReadingAndCleansUpBeforeReturning()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        using var work = new GeexDbContext(fixture.Services);
        using var token = new CancellationTokenSource();
        var stream = new GatedStream(bytes);
        var request = Request(bytes, stream, "Cache");
        var upload = new BlobObjectHandler(work).Handle(request, token.Token);
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var pending = await DB.Collection<BlobObject>().Find(x => x.FileName == request.File.Name).SingleAsync();
            token.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), pending.Id)));
            Assert.False(await DB.Collection<BlobObject>().Find(x => x.Id == pending.Id).AnyAsync());
        }
        finally
        {
            stream.Release.TrySetResult();
            try { await upload; }
            catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task FailedTemporaryDownloadRemovesItsPendingUploadBeforeReturning()
    {
        using var work = new GeexDbContext(fixture.Services);
        var bytes = Guid.NewGuid().ToByteArray();
        var stream = new GatedStream(bytes) { FailRead = true };
        var file = new StreamFile(Guid.NewGuid() + ".zip", () => stream, bytes.Length, "application/zip");
        stream.Release.TrySetResult();
        var request = CreateBlobObjectRequest.ForTemporaryDownload(file);
        await Assert.ThrowsAsync<IOException>(() => new BlobObjectHandler(work).Handle(request, CancellationToken.None));
        Assert.False(await DB.Collection<BlobObject>().Find(x => x.FileName == file.Name).AnyAsync());
    }

    [Fact]
    public async Task ExpiredCacheCannotBeReadWhileThePhysicalFileStillExists()
    {
        using var work = new GeexDbContext(fixture.Services);
        var bytes = Guid.NewGuid().ToByteArray();
        var blob = (BlobObject)await new BlobObjectHandler(work)
            .Handle(Request(bytes, new MemoryStream(bytes), "Cache"), CancellationToken.None);
        await work.SaveChanges();
        var path = Path.Combine(Path.GetTempPath(), blob.Id);
        try
        {
            Assert.True(File.Exists(path));
            blob.ExpireAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await Assert.ThrowsAsync<FileNotFoundException>(async () =>
            {
                await using var stream = await blob.StreamFromStorage();
            });
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task LegacyUploadsWithoutPendingMarkerRemainVisibleAndQueryFiltersStillApply()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        using var work = new GeexDbContext(fixture.Services);
        var blob = (BlobObject)await new BlobObjectHandler(work).Handle(
            Request(bytes, new MemoryStream(bytes), "FileSystem"), CancellationToken.None);
        await work.SaveChanges();
        await DB.Collection<BlobObject>().UpdateOneAsync(x => x.Id == blob.Id,
            Builders<BlobObject>.Update.Unset(x => x.UploadPending));
        Assert.Equal(blob.Id, (await FindVisible(blob.Id))?.Id);
        Assert.Null(await FindVisible(global::MongoDB.Bson.ObjectId.GenerateNewId().ToString()));
    }

    private sealed class GatedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool FailRead { get; init; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task BeforeRead(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            if (FailRead) throw new IOException("Injected upload failure.");
        }

        public override int Read(Span<byte> buffer)
        {
            BeforeRead(CancellationToken.None).GetAwaiter().GetResult();
            return base.Read(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            BeforeRead(CancellationToken.None).GetAwaiter().GetResult();
            return base.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await BeforeRead(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await BeforeRead(cancellationToken);
            return await base.ReadAsync(buffer, offset, count, cancellationToken);
        }
    }
}
