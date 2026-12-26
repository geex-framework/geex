using System.Linq;
using System.Net;
using System;
using System.Threading.Tasks;
using Geex.Extensions.BlobStorage.Core.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

using RestSharp.Extensions;


// ReSharper disable once CheckNamespace
namespace Geex.Extensions.BlobStorage.Extensions
{
    internal static class MicrosoftAspNetCoreBuilderExtension
    {
        public static void UseFileDownload(this IEndpointRouteBuilder endpoints)
        {
            endpoints.Map(endpoints.ServiceProvider.GetRequiredService<BlobStorageModuleOptions>().FileDownloadPath,
                context => DownloadAsync(context, id => context.RequestServices.GetRequiredService<IUnitOfWork>()
                    .Query<IBlobObject>().FirstOrDefault(x => x.Id == id)))
                .AllowAnonymous(); // DownloadAsync 同时支持请求身份/登录 Cookie/单文件下载票据.
        }

        internal static async Task DownloadAsync(HttpContext context, Func<string, IBlobObject?> findBlob)
        {
            var response = context.Response;
            try
            {
                response.Headers.CacheControl = "private, no-store";
                var authenticated = await AuthenticateDownloadAsync(context);
                if (!authenticated && !CacheDownloadTicket.Matches(context))
                {
                    response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                if (!context.Request.Query.TryGetValue("fileId", out var fileId) || string.IsNullOrWhiteSpace(fileId.ToString()))
                {
                    response.StatusCode = (int)HttpStatusCode.BadRequest;
                    return;
                }
                var blobObject = findBlob(fileId.ToString());
                if (blobObject is BlobObject { UploadPending: true } ||
                    blobObject?.StorageType == BlobStorageType.Cache && BlobObject.ActiveCacheExpiry(blobObject) == null)
                    blobObject = null;

                if (!authenticated && blobObject?.StorageType != BlobStorageType.Cache)
                {
                    response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                if (blobObject == null)
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    return;
                }

                await using var stream = await blobObject.StreamFromStorage(context.RequestAborted);
                context.RequestAborted.ThrowIfCancellationRequested();
                response.ContentType = blobObject.MimeType;
                response.ContentLength = blobObject.FileSize;
                response.Headers.ContentDisposition = $"Attachment;FileName*=utf-8''{blobObject.FileName.UrlEncode()}";
                response.Headers.Append("ETag", blobObject.Md5);
                // Keep headers uncommitted until the first successful read and write.
                await stream.CopyToAsync(response.Body, context.RequestAborted);
                await response.CompleteAsync();
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                context.Abort();
            }
            catch (Exception exception)
            {
                context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Geex.BlobStorage.Download")
                    .LogWarning(exception, "File download failed.");
                if (response.HasStarted || context.RequestAborted.IsCancellationRequested)
                {
                    context.Abort();
                    return;
                }
                response.Clear();
                response.StatusCode = (int)HttpStatusCode.InternalServerError;
                response.ContentType = "text/plain; charset=utf-8";
                await response.WriteAsync("File download failed.", context.RequestAborted);
            }
        }

        private static async Task<bool> AuthenticateDownloadAsync(HttpContext context)
        {
            if (context.User.Identities.Any(identity => identity.IsAuthenticated)) return true;
            if (context.Request.Headers.ContainsKey(HeaderNames.Authorization) || context.Request.Headers.Cookie.Count == 0)
                return false;

            const string scheme = CookieAuthenticationDefaults.AuthenticationScheme;
            var schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
            if (schemes == null || await schemes.GetSchemeAsync(scheme) == null) return false;

            var result = await context.AuthenticateAsync(scheme);
            if (result.Principal?.Identity?.IsAuthenticated != true) return false;

            context.User = result.Principal;
            return true;
        }
    }
}
