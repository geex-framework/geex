using System;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.BlobStorage;

internal static class CacheDownloadTicket
{
    private static ITimeLimitedDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Geex.BlobStorage.CacheDownload.v1").ToTimeLimitedDataProtector();

    internal static string Issue(IServiceProvider services, string fileId, DateTimeOffset expiry) =>
        Protector(services).Protect(fileId, expiry);

    internal static bool Matches(HttpContext context)
    {
        var query = context.Request.Query;
        var id = query["fileId"];
        var ticket = query["ticket"];
        if (!HttpMethods.IsGet(context.Request.Method) || id.Count != 1 || ticket.Count != 1 ||
            string.IsNullOrWhiteSpace(id[0]) || string.IsNullOrWhiteSpace(ticket[0]))
            return false;

        try
        {
            return Protector(context.RequestServices).Unprotect(ticket[0]!) == id[0];
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
