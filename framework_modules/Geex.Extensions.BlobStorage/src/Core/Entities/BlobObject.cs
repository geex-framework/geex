using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.BlobStorage.Requests;
using Geex.Storage;
using Geex.Validation;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using MimeKit;

using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.BlobStorage.Core.Entities
{
    /// <summary>
    /// Represents a blob object in the storage system
    /// </summary>
    public partial class BlobObject : Entity<BlobObject>, IBlobObject
    {
        private readonly Task? _streamToStorageTask = null;

        const long MaxCacheSize = 2048L * 1024 * 1024; // 2GB

        public BlobObject(CreateBlobObjectRequest request, IUnitOfWork uow = default)
            : this(request, uow, CancellationToken.None)
        {
        }

        public BlobObject(CreateBlobObjectRequest request, IUnitOfWork uow, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uow?.Attach(this);
            var file = request.File;

            var dataStream = file.OpenReadStream();
            var fileName = dataStream is FileStream fs ? Path.GetFileName(fs.Name) : file.Name;
            this.FileName = fileName;

            this.MimeType = NormalizeContentType(file.ContentType, fileName);
            this.Md5 = request.Md5;
            this.StorageType = request.StorageType;
            this.FileSize = file.Length ?? dataStream.Length;
            this.UploadPending = true;
            this.SaveAsync().GetAwaiter().GetResult();
            uow.Attach(this);
            this._streamToStorageTask = Task.Run(async () =>
            {
                await using (dataStream)
                {
                    await this.StreamToStorage(dataStream, cancellationToken);
                    this.UploadPending = false;
                }
            });
            uow.PreSaveChanges += async () => await this._streamToStorageTask;
            uow.PostSaveChanges += async () =>
            {
                if (!_streamToStorageTask.IsCompletedSuccessfully)
                {
                    using var scope = uow.ServiceProvider.CreateScope();
                    var cleanup = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                    await cleanup.Query<BlobObject>().GetById(Id).DeleteAsync();
                    await cleanup.SaveChanges();
                }
            };
        }


        [Obsolete("for internal use only.", false)]
        internal BlobObject()
        {
        }

        [HotChocolate.GraphQLIgnore]
        public Task WaitForStorageAsync() => _streamToStorageTask ?? Task.CompletedTask;

        public string? FileName { get; set; }
        public string? Md5 { get; set; }
        public string? Url
        {
            get
            {
                var url = $"{ServiceProvider.GetRequiredService<GeexCoreModuleOptions>().Host.TrimEnd('/')}/{ServiceProvider.GetRequiredService<BlobStorageModuleOptions>().FileDownloadPath.Trim('/')}?fileId={Id}";
                return _downloadTicket == null ? url : $"{url}&ticket={_downloadTicket}";
            }
        }

        // 仅保留在此次创建的实体实例上. 重新加载时仍返回需登录的普通地址.
        private string? _downloadTicket;

        internal async Task IssueDownloadTicketAsync()
        {
            await WaitForStorageAsync();
            if (StorageType != BlobStorageType.Cache || ExpireAt is not { } expiry || expiry <= DateTimeOffset.UtcNow)
                throw new InvalidOperationException("The cached file is unavailable.");

            _downloadTicket = CacheDownloadTicket.Issue(ServiceProvider, Id, expiry);
        }

        public long FileSize { get; set; }
        public string? MimeType { get; set; }
        public BlobStorageType StorageType { get; set; }
        public DateTimeOffset? ExpireAt { get; set; }

        // Legacy records have no pending marker and remain queryable without a data migration.
        [HotChocolate.GraphQLIgnore]
        public bool? UploadPending { get; private set; }

        /// <summary>
        /// Calculates appropriate buffer size based on file size
        /// </summary>
        public static int GetBufferSize(long fileLength)
        {
            return fileLength switch
            {
                < 1048576L => 64 * 1024,        // 文件 < 1MB, 使用 64KB 缓冲区
                < 10485760L => 128 * 1024,      // 文件 < 10MB, 使用 128KB 缓冲区
                < 52428800L => 256 * 1024,      // 文件 < 50MB, 使用 256KB 缓冲区
                _ => 512 * 1024,                // 文件 >= 50MB, 使用 512KB 缓冲区
            };
        }

        /// <summary>
        /// Gets file path in the file system
        /// </summary>
        public string GetFilePath()
        {
            var options = this.DbContext.ServiceProvider.GetService<BlobStorageModuleOptions>();
            return Path.Combine(options.FileSystemStoragePath, this.Md5);
        }

        /// <summary>
        /// Processes a stream and calculates MD5 with improved memory efficiency
        /// </summary>
        public static async Task<string> ProcessStreamAsync(Stream inputStream, int bufferSize, MD5 md5Hasher, Func<ReadOnlyMemory<byte>, Task> writeAction, CancellationToken cancellationToken)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
            try
            {
                int bytesRead;
                while ((bytesRead = await inputStream.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken)) > 0)
                {
                    var dataToProcess = buffer.AsMemory(0, bytesRead);
                    md5Hasher.TransformBlock(buffer, 0, bytesRead, null, 0);
                    if (writeAction != null)
                        await writeAction(dataToProcess);
                }
                md5Hasher.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToHexStringLower(md5Hasher.Hash!);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// Implements the IBlobObject.StreamToStorage method
        /// </summary>
        public async Task StreamToStorage(Stream dataStream, CancellationToken cancellationToken = default)
        {
            var bufferSize = GetBufferSize(this.FileSize);
            var logger = this.DbContext.ServiceProvider.GetService<ILogger<BlobObject>>();

            if (this.StorageType == BlobStorageType.Db)
            {
                if (!this.Md5.IsNullOrEmpty() && await FindStoredDbFileAsync(cancellationToken) != null)
                {
                    return;
                }

                var dbFile = this.DbContext.Attach(new DbFile(null));
                using var md5HasherDb = MD5.Create();

                await dbFile.Data.UploadAsync(dataStream, cancellationToken, md5HasherDb);
                var md5HashDb = BitConverter.ToString(md5HasherDb.Hash).Replace("-", "").ToLowerInvariant();

                this.Md5 = md5HashDb;
                dbFile.Md5 = md5HashDb;
                await dbFile.SaveAsync(cancellationToken);
            }
            else if (this.StorageType == BlobStorageType.FileSystem)
            {
                // 异步检查文件存在性
                if (!this.Md5.IsNullOrEmpty())
                {
                    var filePath = this.GetFilePath();
                    if (File.Exists(filePath) && new FileInfo(filePath).Length == this.FileSize)
                    {
                        return;
                    }
                }

                var tempFileName = this.Id + ".upload";
                var options = this.DbContext.ServiceProvider.GetService<BlobStorageModuleOptions>();
                var tempFilePath = Path.Combine(options.FileSystemStoragePath, tempFileName);
                try
                {
                    using var md5HasherFs = MD5.Create();
                    await using var fileStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write,
                        FileShare.None, bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);

                    var md5HashFs = await ProcessStreamAsync(dataStream, bufferSize, md5HasherFs,
                        async (chunk) => await fileStream.WriteAsync(chunk, cancellationToken), cancellationToken);

                    await fileStream.FlushAsync(cancellationToken);
                    await fileStream.DisposeAsync();

                    // Persist the final address before publishing the file, so interrupted writes remain discoverable.
                    this.Md5 = md5HashFs;
                    await this.DbContext.Collection<BlobObject>().UpdateOneAsync(x => x.Id == this.Id,
                        Builders<BlobObject>.Update.Set(x => x.Md5, md5HashFs), cancellationToken: cancellationToken);
                    var finalFilePath = Path.Combine(options.FileSystemStoragePath, md5HashFs);
                    File.Move(tempFilePath, finalFilePath, true);
                }
                finally
                {
                    if (File.Exists(tempFilePath))
                        File.Delete(tempFilePath);
                }
            }
            else if (this.StorageType == BlobStorageType.Cache)
            {
                // 设置过期时间
                this.ExpireAt = DateTimeOffset.Now.AddMinutes(5);

                // 检查大小限制
                if (this.FileSize > MaxCacheSize)
                    throw new InvalidOperationException($"缓存文件大小不得超过[{MaxCacheSize}]！");

                var tempFilePath2 = Path.GetFullPath(Path.Combine(Path.GetTempPath(), this.Id));
                await using var fileStream2 = new FileStream(tempFilePath2, FileMode.Create, FileAccess.Write,
                    FileShare.None, bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
                using var md5HasherCache = MD5.Create();

                var md5HashCache = await ProcessStreamAsync(dataStream, bufferSize, md5HasherCache,
                    async (chunk) =>
                    {
                        await fileStream2.WriteAsync(chunk, cancellationToken);
                    }, cancellationToken);

                await fileStream2.FlushAsync(cancellationToken);
                this.Md5 = md5HashCache;

                // 设置自动删除计时器 - 使用更高效的清理机制
                var deleteTimer = new Timer(async state =>
                {
                    await TryDeleteCacheFileAsync(tempFilePath2, logger);
                }, null, TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);

                // 注册清理回调以避免内存泄漏
                cancellationToken.Register(() => deleteTimer?.Dispose());
            }
            else
                throw new NotImplementedException($"未实现的存储类型: {this.StorageType}");
        }

        /// <summary>
        /// Asynchronously attempts to delete cache file with retry logic
        /// </summary>
        private static async Task TryDeleteCacheFileAsync(string filePath, ILogger logger)
        {
            const int maxRetries = 3;
            for (int retry = 0; retry < maxRetries; retry++)
            {
                try
                {
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                        return;
                    }
                }
                catch (IOException ex) when (retry < maxRetries - 1)
                {
                    logger?.LogWarning(ex, "File is in use, retrying in 1 minute. Attempt {Retry}/{MaxRetries}", retry + 1, maxRetries);
                    await Task.Delay(TimeSpan.FromMinutes(1));
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Failed to delete cache file: {FilePath}", filePath);
                    break;
                }
            }
        }

        /// <summary>
        /// Gets file content type from the provided file
        /// </summary>
        private static string GetContentType(string fileName)
        {
            if (!string.IsNullOrEmpty(fileName))
            {
                return MimeTypes.GetMimeType(fileName);
            }

            return "application/octet-stream";
        }

        private static string NormalizeContentType(string? contentType, string? fileName) =>
            (string.IsNullOrWhiteSpace(contentType) ? GetContentType(fileName!) : contentType).Trim().ToLowerInvariant();

        private Task<DbFile> FindStoredDbFileAsync(CancellationToken cancellationToken) => DbContext.Find<DbFile>()
            .Match(f => f.Eq(x => x.Md5, Md5) & f.Eq(x => x.FileSize, FileSize) & f.Eq(x => x.UploadSuccessful, true))
            .ExecuteFirstAsync(cancellationToken);

        public override async Task<long> DeleteAsync(CancellationToken cancellation = default)
        {
            var context = DbContext ?? throw new InvalidOperationException("删除附件需要工作单元.");
            var md5 = Md5;
            var count = await base.DeleteAsync(cancellation);
            if (count == 0) return 0;

            if (StorageType == BlobStorageType.FileSystem)
            {
                // 文件系统不能随 MongoDB 回滚. 提交后再检查同一存储内的引用.
                var id = Id;
                context.AfterCommit((typeof(BlobObject), id), () => FileCleanup = CleanupFileAsync(context, id, md5));
            }
            else if (StorageType == BlobStorageType.Db && !string.IsNullOrEmpty(md5))
            {
                if (context.Session.IsInTransaction)
                    await DeleteUnreferencedFiles(context, md5, cancellation);
                else
                    context.AfterSave((typeof(DbFile), md5), () => DeleteUnreferencedFiles(context, md5));
            }
            return count;
        }

        // 提交回调会记录异常并继续. 需要确认物理清理结果的调用方可以在提交后等待同一任务.
        internal Task? FileCleanup { get; private set; }

        internal static async Task CleanupFileAsync(DbContext context, string id, string? md5)
        {
            var directory = context.ServiceProvider.GetRequiredService<BlobStorageModuleOptions>().FileSystemStoragePath;
            File.Delete(Path.Combine(directory, id + ".upload"));
            if (!string.IsNullOrEmpty(md5) && !await context.Collection<BlobObject>()
                    .Find(x => x.Md5 == md5 && x.StorageType == BlobStorageType.FileSystem).AnyAsync())
                File.Delete(Path.Combine(directory, md5));
        }

        private static async Task DeleteUnreferencedFiles(DbContext context, string md5, CancellationToken cancellation = default)
        {
            if (await context.Collection<BlobObject>().Find(context.Session,
                    x => x.Md5 == md5 && x.StorageType == BlobStorageType.Db).AnyAsync(cancellation)) return;

            var ids = await context.Collection<DbFile>().Find(context.Session, x => x.Md5 == md5)
                .Project(file => file.Id).ToListAsync(cancellation);
            if (ids.Count > 0) await DB.DeleteAsync<DbFile>(ids, context, cancellation);
        }

        /// <summary>
        /// Streams the file from storage based on storage type
        /// </summary>
        public async Task<Stream> StreamFromStorage(CancellationToken cancellationToken = default)
        {
            if (_streamToStorageTask != default)
            {
                await _streamToStorageTask;
            }
            Stream dataStream;

            if (this.StorageType == BlobStorageType.Db)
            {
                if (this.Md5.IsNullOrEmpty())
                {
                    await this.HandleInvalidBlobAsync(cancellationToken);
                }

                // 使用异步查询
                var dbFile = await FindStoredDbFileAsync(cancellationToken);
                if (dbFile == default)
                {
                    await this.HandleInvalidBlobAsync(cancellationToken);
                }

                dataStream = await dbFile.Data.DownloadAsStreamAsync(4, cancellationToken);
                return dataStream;
            }
            else if (this.StorageType == BlobStorageType.Cache)
            {
                var tempFilePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), this.Id));
                if (!File.Exists(tempFilePath))
                {
                    throw new FileNotFoundException("Cached files only available within 5 minutes.");
                }

                var cachedStream = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    GetBufferSize(this.FileSize), FileOptions.Asynchronous);
                return cachedStream;
            }
            else if (this.StorageType == BlobStorageType.FileSystem)
            {
                if (this.Md5.IsNullOrEmpty())
                {
                    await this.HandleInvalidBlobAsync(cancellationToken);
                }

                var filePath = this.GetFilePath();
                if (!File.Exists(filePath))
                {
                    await this.HandleInvalidBlobAsync(cancellationToken);
                }

                var bufferSize = GetBufferSize(this.FileSize);
                dataStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize,
                    FileOptions.SequentialScan | FileOptions.Asynchronous);
                return dataStream;
            }

            throw new NotImplementedException($"未实现的存储类型: {this.StorageType}");
        }

        /// <summary>
        /// Handles invalid blob by deleting it and throwing exception
        /// </summary>
        private async Task HandleInvalidBlobAsync(CancellationToken cancellationToken)
        {
            throw new BusinessException("File is corrupted, please try upload again.");
        }

        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            return ValidationResult.Success;
        }
    }
}
