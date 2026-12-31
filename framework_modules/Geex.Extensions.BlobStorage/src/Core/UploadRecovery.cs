using System;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.BlobStorage.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.BlobStorage.Core;

internal sealed class UploadRecovery(IServiceScopeFactory scopes, ILogger<UploadRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var indexed = false;
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
                if (!indexed)
                {
                    try
                    {
                        await UploadLease.Collection(context).Indexes.CreateOneAsync(
                            new CreateIndexModel<UploadLease>(Builders<UploadLease>.IndexKeys.Ascending(x => x.Until)),
                            cancellationToken: stoppingToken);
                        await DbContentCleanup.Collection(context).Indexes.CreateOneAsync(
                            new CreateIndexModel<DbContentCleanup>(Builders<DbContentCleanup>.IndexKeys.Ascending(x => x.NextAttempt)),
                            cancellationToken: stoppingToken);
                        indexed = true;
                    }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogError(error, "Could not index upload recovery queues.");
                    }
                }
                await RecoverAsync(context, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError(error, "Could not scan staged uploads."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static async Task RecoverAsync(DbContext context, CancellationToken token)
    {
        try { CacheFiles.Recover(context, token); }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            context.Logger.LogError(error, "Could not scan expired downloads.");
        }
        try { await DbContentCleanup.RecoverAsync(context, token); }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            context.Logger.LogError(error, "Could not scan Db content cleanup jobs.");
        }
        var now = DateTime.UtcNow;
        var expired = await UploadLease.Collection(context).Find(x => x.Until <= now)
            .SortBy(x => x.Until).Limit(100).ToListAsync(token);
        foreach (var upload in expired)
        {
            token.ThrowIfCancellationRequested();
            try { await upload.ReleaseAsync(context, true, token); }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                context.Logger.LogError(error, "Could not release staged upload {BlobId}.", upload.Id);
            }
        }
    }
}
