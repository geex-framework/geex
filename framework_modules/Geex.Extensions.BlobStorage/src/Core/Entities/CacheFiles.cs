using System;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Entities;

namespace Geex.Extensions.BlobStorage.Core.Entities;

// 只有保留文件的实例才能清理它. 到期时间与文件一起原子发布, 不依赖 Blob 元数据或进程内定时器.
internal static class CacheFiles
{
    private const string Extension = ".geex-cache";

    internal static string DirectoryPath(DbContext context)
    {
        var options = context.ServiceProvider.GetRequiredService<BlobStorageModuleOptions>();
        var database = context.Collection<BlobObject>().Database.DatabaseNamespace.DatabaseName;
        return Path.Combine(options.CacheStoragePath, "db-" + Uri.EscapeDataString(database));
    }

    private static string Prefix(DbContext context, string id) => ObjectId.TryParse(id, out _)
        ? Path.Combine(DirectoryPath(context), id)
        : throw new InvalidOperationException("Unexpected cache identifier.");

    internal static string Stage(DbContext context, string id)
    {
        Directory.CreateDirectory(DirectoryPath(context));
        return Prefix(context, id) + ".upload";
    }

    internal static string Published(DbContext context, string id, DateTimeOffset expiry)
        => Prefix(context, id) + "." + expiry.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + Extension;

    internal static void Abandon(DbContext context, string id)
    {
        var path = Prefix(context, id);
        var directory = DirectoryPath(context);
        if (!Directory.Exists(directory)) return;
        File.Delete(path + ".upload");
        foreach (var file in Directory.EnumerateFiles(directory, id + ".*" + Extension))
            if (TryReadExpiry(file, out _)) File.Delete(file);
    }

    private static bool TryReadExpiry(string path, out long expiry)
    {
        expiry = 0;
        var name = Path.GetFileName(path);
        return name.Length == 24 + 1 + 13 + Extension.Length && name[24] == '.' &&
            name.EndsWith(Extension, StringComparison.Ordinal) && ObjectId.TryParse(name[..24], out _) &&
            long.TryParse(name.AsSpan(25, 13), NumberStyles.None, CultureInfo.InvariantCulture, out expiry);
    }

    internal static void Recover(DbContext context, CancellationToken token)
    {
        var directory = DirectoryPath(context);
        if (!Directory.Exists(directory)) return;
        var now = (context.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();
        foreach (var file in Directory.EnumerateFiles(directory, "*" + Extension))
        {
            token.ThrowIfCancellationRequested();
            if (!TryReadExpiry(file, out var expiry) || expiry > now) continue;
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                context.Logger.LogWarning(error, "Could not remove expired cache file {FileName}.", Path.GetFileName(file));
            }
        }
    }
}
