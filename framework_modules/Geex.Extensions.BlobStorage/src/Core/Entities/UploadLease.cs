using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.BlobStorage.Core.Entities;

/// <summary>Independent of the caller's transaction, including transactions started before the upload.</summary>
internal sealed class UploadLease
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);
    public string Id { get; init; } = null!;
    public string Operation { get; init; } = Guid.NewGuid().ToString("N");
    public string Storage { get; init; } = null!;
    public string? Md5 { get; set; }
    public string? DbFileId { get; set; }
    public DateTime Until { get; set; } = DateTime.UtcNow + Lifetime;
    public bool Releasing { get; set; }

    internal static IMongoCollection<UploadLease> Collection(DbContext context) =>
        context.Collection<BlobObject>().Database.GetCollection<UploadLease>("BlobUploadLease");

    internal static Task<bool> HasOtherUploadAsync(DbContext context, string id, BlobStorageType storage, string md5,
        CancellationToken token) => Collection(context).Find(x => x.Id != id && !x.Releasing &&
            x.Storage == storage.Value && x.Md5 == md5).AnyAsync(token);

    // A lost acknowledgement and a rollback both reach this path. Only our unpublished row can be removed.
    internal async Task ReleaseAsync(DbContext context, bool expired, CancellationToken token)
    {
        var leases = Collection(context);
        var now = DateTime.UtcNow;
        var claim = Builders<UploadLease>.Filter.Where(x => x.Id == Id && x.Operation == Operation);
        if (expired) claim &= Builders<UploadLease>.Filter.Lte(x => x.Until, now);
        else claim &= Builders<UploadLease>.Filter.Eq(x => x.Releasing, false);
        var pending = await leases.FindOneAndUpdateAsync(claim,
            Builders<UploadLease>.Update.Set(x => x.Releasing, true).Set(x => x.Until, now + Lifetime),
            cancellationToken: token);
        if (pending == null) return;

        var blobs = context.Collection<BlobObject>();
        await blobs.DeleteOneAsync(x => x.Id == Id && x.UploadPending == true && x.UploadOperation == Operation, token);
        if (!await blobs.Find(x => x.Id == Id).AnyAsync(token))
        {
            if (Storage == BlobStorageType.FileSystem.Value)
                await BlobObject.CleanupFileAsync(context, Id, pending.Md5, token);
            else if (Storage == BlobStorageType.Cache.Value)
                File.Delete(Path.Combine(Path.GetTempPath(), Id));
            else if (Storage == BlobStorageType.Db.Value)
            {
                if (pending.DbFileId != null && !await context.Collection<DbFile>()
                        .Find(x => x.Id == pending.DbFileId && x.UploadSuccessful && x.Md5 != null).AnyAsync(token))
                    await DB.DeleteAsync<DbFile>(pending.DbFileId, context, token);
                if (pending.Md5 != null)
                    await BlobObject.DeleteUnreferencedFiles(context, pending.Md5, token);
            }
        }
        await leases.DeleteOneAsync(x => x.Id == Id && x.Operation == Operation && x.Releasing, token);
    }
}

internal sealed class BlobUpload
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IMongoCollection<UploadLease> _leases;
    private readonly ILogger<BlobObject>? _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renew;
    private int _finished;
    private readonly UploadLease _lease;
    internal string Operation => _lease.Operation;

    internal BlobUpload(DbContext context, BlobObject blob)
    {
        _scopes = context.ServiceProvider.GetRequiredService<IServiceScopeFactory>();
        _logger = context.ServiceProvider.GetService<ILogger<BlobObject>>();
        _leases = UploadLease.Collection(context);
        _lease = new UploadLease { Id = blob.Id, Storage = blob.StorageType.Value };
        _leases.InsertOne(_lease);
        _renew = RenewAsync(_stop.Token);
    }

    private async Task RenewAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(UploadLease.Lifetime / 4);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try { await ExtendAsync(token); }
                catch (MongoException error)
                {
                    _logger?.LogWarning(error, "Could not renew upload {BlobId}.", _lease.Id);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _logger?.LogError(error, "Stopped renewing upload {BlobId}.", _lease.Id); }
    }

    internal async Task ExtendAsync(CancellationToken token, string? md5 = null, string? dbFileId = null)
    {
        var update = Builders<UploadLease>.Update.Max(x => x.Until, DateTime.UtcNow + UploadLease.Lifetime);
        if (md5 != null) update = update.Set(x => x.Md5, md5);
        if (dbFileId != null) update = update.Set(x => x.DbFileId, dbFileId);
        var result = await _leases.UpdateOneAsync(x => x.Id == _lease.Id && x.Operation == _lease.Operation && !x.Releasing,
            update, cancellationToken: token);
        if (result.MatchedCount != 1) throw new InvalidOperationException("The upload is no longer active.");
    }

    internal async Task FinishAsync(bool committed)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        await _stop.CancelAsync();
        await _renew;
        _stop.Dispose();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            if (committed)
                await _leases.DeleteOneAsync(x => x.Id == _lease.Id && x.Operation == _lease.Operation, timeout.Token);
            else
            {
                using var scope = _scopes.CreateScope();
                await _lease.ReleaseAsync(scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext, false, timeout.Token);
            }
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "Upload {BlobId} requires recovery.", _lease.Id);
        }
    }
}
