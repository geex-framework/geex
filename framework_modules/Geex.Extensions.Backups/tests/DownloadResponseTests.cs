using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using System.Text;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Extensions.BlobStorage.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Geex.Extensions.Backups.Tests;

public class DownloadResponseTests
{
    [Fact]
    public async Task ADownloadTicketIsBoundToOneUnexpiredCacheFile()
    {
        var bytes = "template archive"u8.ToArray();
        var blob = TestBlob.Create(bytes.Length, _ => Task.FromResult<Stream>(new MemoryStream(bytes)), "module.zip", "application/zip");
        var meta = (BlobObject)blob;
        meta.StorageType = BlobStorageType.Cache;
        meta.ExpireAt = DateTimeOffset.UtcNow.AddMinutes(5);
        var lookups = 0;
        await using var server = await DownloadServer.Start(id => { lookups++; return id == "archive" ? blob : null; }, signIn: false);
        var ticket = server.Ticket("archive", meta.ExpireAt.Value);
        var url = "/download?fileId=archive&ticket=" + ticket;
        using var response = await server.Client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, lookups);

        foreach (var path in new[] {
            "/download?fileId=archive", "/download?fileId=other&ticket=" + ticket,
            "/download?fileId=archive&ticket=invalid", url + "&fileId=other", url + "&ticket=invalid",
            "/download?fileId=archive&ticket=" + server.Ticket("archive", DateTimeOffset.UtcNow.AddMinutes(-1))
        })
        {
            using var denied = await server.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            Assert.Null(denied.Content.Headers.ContentDisposition);
        }
        Assert.Equal(1, lookups);

        meta.ExpireAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var expiredFile = await server.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredFile.StatusCode);
        meta.ExpireAt = DateTimeOffset.UtcNow.AddMinutes(5);
        meta.StorageType = BlobStorageType.FileSystem;
        using var ordinary = await server.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, ordinary.StatusCode);
    }

    [Theory]
    [InlineData("/download?fileId=test", null)]
    [InlineData("/download?fileId=missing", ".AspNetCore.Cookies=invalid")]
    [InlineData("/download", null)]
    public async Task AnonymousDownloadsReturn401BeforeLookup(string path, string? cookie)
    {
        var lookups = 0;
        await using var server = await DownloadServer.Start(_ => { lookups++; return null; }, signIn: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie != null) request.Headers.Add("Cookie", cookie);
        using var response = await server.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, lookups);
    }

    [Fact]
    public async Task AnInvalidAuthorizationHeaderDoesNotFallBackToTheLoginCookie()
    {
        await using var server = await DownloadServer.Start(_ => null);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/download?fileId=test");
        request.Headers.Authorization = new("Bearer", "invalid");
        using var response = await server.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SignedInDownloadTreatsExpiredCacheAsMissingBeforeOpeningTheFile()
    {
        var opened = false;
        var blob = TestBlob.Create(4, _ =>
        {
            opened = true;
            return Task.FromResult<Stream>(new MemoryStream(new byte[4]));
        });
        var cache = (BlobObject)blob;
        cache.StorageType = BlobStorageType.Cache;
        cache.ExpireAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await using var server = await DownloadServer.Start(_ => blob);
        using var response = await server.Client.GetAsync("/download?fileId=test");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(opened);
    }

    [Fact]
    public async Task TwoSeparateLoginCookiesCanDownloadTheSameBlob()
    {
        var data = Encoding.UTF8.GetBytes("one shared attachment");
        var blob = TestBlob.Create(data.Length, _ => Task.FromResult<Stream>(new MemoryStream(data)));
        await using var server = await DownloadServer.Start(id => id == "shared" ? blob : null);
        using var secondReader = new HttpClient(new HttpClientHandler { UseProxy = false })
        { BaseAddress = server.Client.BaseAddress };
        using var login = await secondReader.PostAsync("/test-session/second-reader", null);
        login.EnsureSuccessStatusCode();

        foreach (var reader in new[] { server.Client, secondReader })
        {
            using var response = await reader.GetAsync("/download?fileId=shared");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(data, await response.Content.ReadAsByteArrayAsync());
        }
    }

    [Theory]
    [InlineData("document.txt", "text/plain")]
    [InlineData("backup.archive.gz", "application/gzip")]
    public async Task SuccessfulDownloadsPreserveBytesHeadersAndDisposeTheStream(string name, string mimeType)
    {
        var data = Encoding.UTF8.GetBytes("isolated download verification");
        if (name.EndsWith(".gz"))
        {
            using var archive = new MemoryStream();
            using (var gzip = new GZipStream(archive, CompressionMode.Compress, leaveOpen: true)) gzip.Write(data);
            data = archive.ToArray();
        }
        var source = new ControlledStream(data);
        var blob = TestBlob.Create(data.LongLength, _ => Task.FromResult<Stream>(source), name, mimeType);
        await using var server = await DownloadServer.Start(_ => blob);

        using var response = await server.Client.GetAsync("/download?fileId=test");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(data, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(data.LongLength, response.Content.Headers.ContentLength);
        Assert.Equal(name, response.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal(mimeType, response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);
        await source.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("/download", HttpStatusCode.BadRequest)]
    [InlineData("/download?fileId=", HttpStatusCode.BadRequest)]
    [InlineData("/download?fileId=%20", HttpStatusCode.BadRequest)]
    [InlineData("/download?fileId=missing", HttpStatusCode.NotFound)]
    public async Task MissingParametersAndMetadataDoNotReturnAnAttachment(string path, HttpStatusCode status)
    {
        await using var server = await DownloadServer.Start(_ => null);
        using var response = await server.Client.GetAsync(path);
        Assert.Equal(status, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }

    [Fact]
    public async Task OpeningAMissingArchiveReturnsAnErrorWithoutDownloadHeaders()
    {
        var blob = TestBlob.Create(123, _ => throw new FileNotFoundException("isolated missing archive"));
        await using var server = await DownloadServer.Start(_ => blob);
        using var response = await server.Client.GetAsync("/download?fileId=test");
        await AssertFailureResponse(response);
    }

    [Fact]
    public async Task FirstReadFailureCanStillReturnANonSuccessResponse()
    {
        var source = new ControlledStream([1, 2, 3], failAfterReads: 0);
        var blob = TestBlob.Create(3, _ => Task.FromResult<Stream>(source));
        await using var server = await DownloadServer.Start(_ => blob);
        using var response = await server.Client.GetAsync("/download?fileId=test");
        await AssertFailureResponse(response);
        await source.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialOrShortArchivesCannotCompleteAsSuccessfulDownloads(bool shortRead)
    {
        var source = new ControlledStream([1, 2, 3], failAfterReads: shortRead ? -1 : 1, chunkSize: 1);
        var blob = TestBlob.Create(10, _ => Task.FromResult<Stream>(source));
        await using var server = await DownloadServer.Start(_ => blob);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => server.Client.GetByteArrayAsync("/download?fileId=test"));
        await source.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ImmediateEndOfStreamCannotCompleteANonemptyArchiveDownload()
    {
        var source = new ControlledStream([]);
        var blob = TestBlob.Create(10, _ => Task.FromResult<Stream>(source));
        await using var server = await DownloadServer.Start(_ => blob);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => server.Client.GetByteArrayAsync("/download?fileId=test"));
        await source.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ClientCancellationCancelsTheReadAndDisposesTheStream()
    {
        var source = new ControlledStream([1, 2, 3], chunkSize: 1, waitAfterFirstRead: true);
        var blob = TestBlob.Create(3, token =>
        {
            Assert.True(token.CanBeCanceled);
            return Task.FromResult<Stream>(source);
        });
        await using var server = await DownloadServer.Start(_ => blob);
        using var cancellation = new CancellationTokenSource();
        var request = server.Client.GetByteArrayAsync("/download?fileId=test", cancellation.Token);
        await source.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await source.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(source.ReadCancelled);
    }

    private static async Task AssertFailureResponse(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Null(response.Headers.CacheControl);
        Assert.Equal("File download failed.", await response.Content.ReadAsStringAsync());
    }

    private sealed class TestBlob : BlobObject, IBlobObject
    {
        private Func<CancellationToken, Task<Stream>> _open = null!;

        public static IBlobObject Create(long size, Func<CancellationToken, Task<Stream>> open,
            string name = "backup.archive.gz", string mimeType = "application/gzip")
        {
            return new TestBlob { FileSize = size, FileName = name, MimeType = mimeType,
                Md5 = "test-checksum", _open = open };
        }

        Task<Stream> IBlobObject.StreamFromStorage(CancellationToken cancellationToken) => _open(cancellationToken);
    }

    private sealed class DownloadServer(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public string Ticket(string id, DateTimeOffset expiry) => CacheDownloadTicket.Issue(app.Services, id, expiry);

        public static async Task<DownloadServer> Start(Func<string, IBlobObject?> findBlob, bool signIn = true)
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer().AddCookie();
            var app = builder.Build();
            app.UseAuthentication();
            app.MapPost("/test-session/{name}", (string name, HttpContext context) => context.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)],
                    CookieAuthenticationDefaults.AuthenticationScheme))));
            app.Map("/download", context => MicrosoftAspNetCoreBuilderExtension.DownloadAsync(context, findBlob));
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
            if (signIn)
            {
                using var login = await client.PostAsync("/test-session/reader", null);
                login.EnsureSuccessStatusCode();
            }
            return new DownloadServer(app, client);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class ControlledStream(byte[] data, int failAfterReads = -1, int chunkSize = int.MaxValue,
        bool waitAfterFirstRead = false) : Stream
    {
        private int _offset;
        private int _reads;
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ReadCancelled { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.LongLength;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads == failAfterReads) throw new IOException("isolated read failure");
            if (waitAfterFirstRead && _reads > 0)
            {
                Waiting.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                catch (OperationCanceledException) { ReadCancelled = true; throw; }
            }
            var count = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _offset);
            data.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            _reads++;
            return count;
        }

        protected override void Dispose(bool disposing) { Disposed.TrySetResult(); base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
