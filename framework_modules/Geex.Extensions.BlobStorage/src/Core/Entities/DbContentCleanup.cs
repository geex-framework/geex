using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.BlobStorage.Core.Entities;

/// <summary>持久化一次移除后的核账依据. 即使文件行已经删除, 仍能按原文件 Id 继续清理二进制块.</summary>
internal sealed class DbContentCleanup
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string BlobId { get; init; }
    public required string Md5 { get; init; }
    public string? FileId { get; set; }
    public DateTime NextAttempt { get; set; } = DateTime.UtcNow;
    public string? Owner { get; set; }

    internal static IMongoCollection<DbContentCleanup> Collection(DbContext context)
        => context.Collection<BlobObject>().Database.GetCollection<DbContentCleanup>("BlobDbCleanup");

    internal static async Task ScheduleAsync(DbContext context, string blobId, string md5, CancellationToken token)
    {
        var job = new DbContentCleanup { BlobId = blobId, Md5 = md5 };
        var jobs = Collection(context);
        if (context.Session.IsInTransaction)
        {
            await jobs.InsertOneAsync(context.Session, job, cancellationToken: token);
            context.AfterCommit(job, () => job.RunAsync(context, default));
            return;
        }

        // 单机宿主直到 SaveChanges 才实际删除元数据. 先登记, 回滚时只有原资源仍存在才撤销任务.
        await jobs.InsertOneAsync(job, cancellationToken: token);
        context.EnlistResource(job, () => job.RunAsync(context, default), async () =>
        {
            if (await context.Collection<BlobObject>().Find(x => x.Id == blobId).AnyAsync())
                await jobs.DeleteOneAsync(x => x.Id == job.Id);
        });
    }

    internal static async Task RecoverAsync(DbContext context, CancellationToken token)
    {
        var now = DateTime.UtcNow;
        var jobs = await Collection(context).Find(x => x.NextAttempt <= now).SortBy(x => x.NextAttempt).Limit(100).ToListAsync(token);
        foreach (var job in jobs)
        {
            token.ThrowIfCancellationRequested();
            try { await job.RunAsync(context, token); }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                context.Logger.LogError(ex, "Failed to recover Db content for blob {BlobId}.", job.BlobId);
            }
        }
    }

    private async Task RunAsync(DbContext context, CancellationToken token)
    {
        var jobs = Collection(context);
        var now = DateTime.UtcNow;
        // 单机扫描可能早于保存. 仅延后下次扫描, 保留提交回调立即领取的资格.
        if (await context.Collection<BlobObject>().Find(x => x.Id == BlobId).AnyAsync(token))
        {
            await jobs.UpdateOneAsync(x => x.Id == Id && x.NextAttempt <= now,
                Builders<DbContentCleanup>.Update.Unset(x => x.Owner).Set(x => x.NextAttempt, now + UploadLease.Lifetime),
                cancellationToken: token);
            return;
        }
        var owner = Guid.NewGuid().ToString("N");
        var claim = await jobs.FindOneAndUpdateAsync(x => x.Id == Id && (x.Owner == null || x.NextAttempt <= now),
            Builders<DbContentCleanup>.Update.Set(x => x.Owner, owner).Set(x => x.NextAttempt, now + UploadLease.Lifetime),
            cancellationToken: token);
        if (claim == null) return;
        var mine = Builders<DbContentCleanup>.Filter.Where(x => x.Id == Id && x.Owner == owner);
        try
        {
            if (claim.FileId != null)
            {
                var file = await context.Collection<DbFile>().Find(x => x.Id == claim.FileId).FirstOrDefaultAsync(token);
                if (file == null || file.Md5 == Md5 && !file.UploadSuccessful && file.ReuseStamp == Id)
                    await DB.DeleteAsync<DbFile>(claim.FileId, context, token);
            }
            await DeleteUnreferencedAsync(context, Md5, token, async fileId =>
            {
                var saved = await jobs.UpdateOneAsync(mine, Builders<DbContentCleanup>.Update.Set(x => x.FileId, fileId),
                    cancellationToken: token);
                return saved.MatchedCount == 1 ? Id : null;
            });
            await jobs.DeleteOneAsync(mine, token);
        }
        catch
        {
            // 整个进程退出时由领取期限兜底. 普通故障在下一轮扫描即可重试.
            await jobs.UpdateOneAsync(mine, Builders<DbContentCleanup>.Update.Set(x => x.NextAttempt, DateTime.UtcNow)
                .Unset(x => x.Owner), cancellationToken: token);
            throw;
        }
    }

    internal static async Task DeleteUnreferencedAsync(DbContext context, string md5, CancellationToken token,
        Func<string, Task<string?>>? remember = null)
    {
        var files = context.Collection<DbFile>();
        var candidates = await files.Find(x => x.Md5 == md5)
            .Project(file => new { file.Id, file.ReuseStamp }).ToListAsync(token);
        if (candidates.Count == 0 || await BlobObject.HasReferencesAsync(context, "", BlobStorageType.Db, md5, token)) return;

        foreach (var file in candidates)
        {
            var stamp = remember == null ? Guid.NewGuid().ToString("N") : await remember(file.Id);
            if (stamp == null) return;
            // 与复用方竞争同一行. 只有本次停用的文件才能按已记住的 Id 直接继续级联.
            var retired = await files.UpdateOneAsync(
                x => x.Id == file.Id && x.Md5 == md5 && x.ReuseStamp == file.ReuseStamp,
                Builders<DbFile>.Update.Set(x => x.UploadSuccessful, false).Set(x => x.ReuseStamp, stamp),
                cancellationToken: token);
            if (retired.MatchedCount == 1) await DB.DeleteAsync<DbFile>(file.Id, context, token);
        }
    }
}
