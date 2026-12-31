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
using MongoDB.Entities.Interceptors;
using MongoDB.Bson.Serialization.Attributes;

namespace Geex.Extensions.BlobStorage.Core.Entities
{
    /// <summary>
    /// Represents a blob object in the storage system
    /// </summary>
    public partial class BlobObject : Entity<BlobObject>, IBlobObject, ISaveIntercepted
    {
        private Task? _streamToStorageTask;
        private BlobUpload? _upload;
        private CancellationTokenSource? _writing;

        [BsonElement, BsonIgnoreIfNull]
        internal string? UploadOperation { get; private set; }

        private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
        const long MaxCacheSize = 2048L * 1024 * 1024; // 2GB

        public BlobObject(CreateBlobObjectRequest request, IUnitOfWork uow = default)
            : this(request, uow, CancellationToken.None)
        {
        }

        public BlobObject(CreateBlobObjectRequest request, IUnitOfWork uow, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(uow);
            uow.Attach(this);
            StartUpload(request, uow, cancellationToken);
        }

        internal static async Task<BlobObject> CreateBoundAsync(CreateBlobObjectRequest request, IUnitOfWork uow,
            Func<string, CancellationToken, Task> bind, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
#pragma warning disable CS0618
            var blob = uow.Attach(new BlobObject());
#pragma warning restore CS0618
            await bind(blob.Id, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            blob.StartUpload(request, uow, cancellationToken);
            return blob;
        }

        private void StartUpload(CreateBlobObjectRequest request, IUnitOfWork uow, CancellationToken cancellationToken)
        {
            var file = request.File;

            var dataStream = file.OpenReadStream();
            try
            {
                FileName = dataStream is FileStream fs ? Path.GetFileName(fs.Name) : file.Name;
                MimeType = NormalizeContentType(file.ContentType, FileName);
                StorageType = request.StorageType;
                Md5 = StorageType == BlobStorageType.FileSystem && IsDigest(request.Md5)
                    ? request.Md5!.ToLowerInvariant() : request.Md5;
                FileSize = file.Length ?? dataStream.Length;
                UploadPending = true;
                _upload = new BlobUpload(uow.DbContext, this);
                UploadOperation = _upload.Operation;
                uow.DbContext.EnlistResource(this, CommitUploadAsync, AbandonUploadAsync);
                this.SaveAsync(cancellationToken).GetAwaiter().GetResult();
                _writing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _streamToStorageTask = Task.Run(async () =>
                {
                    await using (dataStream)
                    {
                        await StreamToStorage(dataStream, _writing.Token);
                        UploadPending = false;
                        UploadOperation = null;
                    }
                });
                uow.PreSaveChanges += CompleteUploadAsync;
            }
            catch
            {
                dataStream.Dispose();
                throw;
            }
        }

        async Task ISaveIntercepted.InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
        {
            if (originalValue is not BlobObject { UploadPending: true, UploadOperation: { } operation } || UploadPending == true) return;
            if (_upload?.Operation != operation || UploadPending != false)
                throw new InvalidOperationException("This upload has not completed.");
            await _upload.ExtendAsync(CancellationToken.None);
            context.AddUpdateFilter(Builders<BlobObject>.Filter.Where(x => x.UploadPending == true && x.UploadOperation == operation));
        }

        private Task CommitUploadAsync()
        {
            _writing?.Dispose();
            if (DbContext != null) DbContext.PreSaveChanges -= CompleteUploadAsync;
            return _upload!.FinishAsync(DbContext != null && UploadPending == false);
        }

        private async Task AbandonUploadAsync()
        {
            // A caller using Create directly may dispose before the background writer has finished.
            if (_writing != null) await _writing.CancelAsync();
            try { await WaitForStorageAsync(); }
            catch { /* Preserve the original business or storage error. */ }
            finally { _writing?.Dispose(); }
            await _upload!.FinishAsync(false);
        }

        internal async Task CompleteUploadAsync()
        {
            try { await WaitForStorageAsync(); }
            catch
            {
                await _upload!.FinishAsync(false);
                throw;
            }
        }

        [Obsolete("for internal use only.", false)]
        internal BlobObject()
        {
        }

        [HotChocolate.GraphQLIgnore]
        public Task WaitForStorageAsync() => _streamToStorageTask ?? Task.CompletedTask;

        public string? FileName { get; set; }
        public string? Md5 { get; set; }
        // DbContext 直查/投影等绕过实体挂载管线的路径（如 PIMS 附件计算属性 Collection<BlobObject>().Find）
        // 物化出的实例 ServiceProvider 为 null（fcb68c59 可空化注释同源坑），原单表达式直接解引用导致
        // 任何带附件的资产/实体列表查询整单 NRE 500（2026-12-28 走查回归-1）。此处判空回退相对下载路径，
        // 前端已约定对相对 /download 地址补 api 域前缀（ba88033fc 同口径），下载仍可用。
        public string? Url
        {
            get
            {
                var host = ServiceProvider?.GetService<GeexCoreModuleOptions>()?.Host?.TrimEnd('/');
                var path = ServiceProvider?.GetService<BlobStorageModuleOptions>()?.FileDownloadPath?.Trim('/');
                if (string.IsNullOrEmpty(path)) path = "download";
                var url = string.IsNullOrEmpty(host) ? $"/{path}?fileId={Id}" : $"{host}/{path}?fileId={Id}";
                return _downloadTicket == null ? url : $"{url}&ticket={_downloadTicket}";
            }
        }

        // 仅保留在此次创建的实体实例上. 重新加载时仍返回需登录的普通地址.
        private string? _downloadTicket;

        internal static DateTimeOffset? ActiveCacheExpiry(IBlobObject blob) =>
            blob.StorageType == BlobStorageType.Cache && blob.ExpireAt > DateTimeOffset.UtcNow ? blob.ExpireAt : null;

        internal void IssueDownloadTicket()
        {
            if (ActiveCacheExpiry(this) is not { } expiry)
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

        /// <summary>回收站标记（查询口径）：非 null/true 表示已软删除。用 != true 匹配存量缺失文档（同 UploadPending 口径）。</summary>
        [HotChocolate.GraphQLIgnore]
        public bool? Recycled { get; set; }

        /// <summary>回收站标记：非空表示已软删除。常规查询与下载均不可见，可恢复；彻底删除由 PurgeRecycledBlobObjects 执行。</summary>
        [HotChocolate.GraphQLIgnore]
        public DateTimeOffset? RecycledOn { get; set; }

        /// <summary>移入回收站的操作人标识。</summary>
        [HotChocolate.GraphQLIgnore]
        public string? RecycledBy { get; set; }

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
            return Path.Combine(options.FileSystemStoragePath, IsDigest(Md5) ? Md5!.ToLowerInvariant() : Md5);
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

            if (_upload != null && IsDigest(Md5)) await _upload.ExtendAsync(cancellationToken, Md5);
            if (this.StorageType == BlobStorageType.Db)
            {
                if (!Md5.IsNullOrEmpty() && await TryReuseDbFileAsync(cancellationToken))
                {
                    return;
                }

                var dbFile = this.DbContext.Attach(new DbFile(null));
                if (_upload != null) await _upload.ExtendAsync(cancellationToken, dbFileId: dbFile.Id);
                using var md5HasherDb = MD5.Create();

                await dbFile.Data.UploadAsync(dataStream, cancellationToken, md5HasherDb);
                var md5HashDb = BitConverter.ToString(md5HasherDb.Hash).Replace("-", "").ToLowerInvariant();

                this.Md5 = md5HashDb;
                if (_upload != null) await _upload.ExtendAsync(cancellationToken, md5HashDb);
                dbFile.Md5 = md5HashDb;
                await dbFile.SaveAsync(cancellationToken);
            }
            else if (this.StorageType == BlobStorageType.FileSystem)
            {
                // 异步检查文件存在性
                if (IsDigest(Md5))
                {
                    using var reuse = await LockContentAsync(DbContext, Md5!, cancellationToken);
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

                    Md5 = md5HashFs;
                    if (_upload != null) await _upload.ExtendAsync(cancellationToken, Md5);
                    using var guard = await LockContentAsync(DbContext, md5HashFs, cancellationToken);
                    var finalFilePath = Path.Combine(options.FileSystemStoragePath, md5HashFs);
                    if (!File.Exists(finalFilePath) || new FileInfo(finalFilePath).Length != FileSize)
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
                if (FileSize > MaxCacheSize)
                    throw new InvalidOperationException($"缓存文件大小不得超过[{MaxCacheSize}].");

                var path = CacheFiles.Stage(DbContext, Id);
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
                try
                {
                    await using (stream)
                    {
                        using var hasher = MD5.Create();
                        Md5 = await ProcessStreamAsync(dataStream, bufferSize, hasher,
                            chunk => stream.WriteAsync(chunk, cancellationToken).AsTask(), cancellationToken);
                        await stream.FlushAsync(cancellationToken);
                    }
                    ExpireAt = DateTimeOffset.UtcNow.Add(CacheLifetime);
                    File.Move(path, CacheFiles.Published(DbContext, Id, ExpireAt.Value));
                }
                catch
                {
                    try { File.Delete(path); }
                    catch (Exception error) { logger?.LogError(error, "Could not remove cache upload {BlobId}.", Id); }
                    throw;
                }
            }
            else
                throw new NotImplementedException($"未实现的存储类型: {this.StorageType}");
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

        private FilterDefinition<DbFile> CompleteDbFile => Builders<DbFile>.Filter.Where(
            file => file.Md5 == Md5 && file.FileSize == FileSize && file.UploadSuccessful);

        private async Task<bool> TryReuseDbFileAsync(CancellationToken token)
        {
            // 复用可能晚于最后一次引用检查. 在调用方的事务快照外与清理竞争同一行.
            var claim = Builders<DbFile>.Update.Set(x => x.ReuseStamp, Guid.NewGuid().ToString("N"));
            var result = await DbContext.Collection<DbFile>().UpdateOneAsync(CompleteDbFile, claim, cancellationToken: token);
            return result.MatchedCount == 1;
        }

        private Task<DbFile> FindStoredDbFileAsync(CancellationToken cancellationToken) => DbContext.Find<DbFile>()
            .Match(_ => CompleteDbFile)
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
                await DbContentCleanup.ScheduleAsync(context, Id, md5, cancellation);
            }
            return count;
        }

        // 提交回调会记录异常并继续. 需要确认物理清理结果的调用方可以在提交后等待同一任务.
        internal Task? FileCleanup { get; private set; }

        private static bool IsDigest(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);

        // Serialize only publication and the final reference check on shared storage.
        private static async Task<FileStream> LockContentAsync(DbContext context, string md5, CancellationToken token)
        {
            var directory = context.ServiceProvider.GetRequiredService<BlobStorageModuleOptions>().FileSystemStoragePath;
            var path = Path.Combine(directory, md5 + ".publishing");
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None, 1, FileOptions.DeleteOnClose);
                }
                catch (IOException) when (attempt < 100) { await Task.Delay(50, token); }
            }
        }

        internal static async Task CleanupFileAsync(DbContext context, string id, string? md5, CancellationToken token = default)
        {
            var directory = context.ServiceProvider.GetRequiredService<BlobStorageModuleOptions>().FileSystemStoragePath;
            File.Delete(Path.Combine(directory, id + ".upload"));
            if (!IsDigest(md5)) return;
            var digest = md5!.ToLowerInvariant();
            using var guard = await LockContentAsync(context, digest, token);
            if (await HasReferencesAsync(context, id, BlobStorageType.FileSystem, digest, token)) return;
            File.Delete(Path.Combine(directory, digest));
        }

        // 提交先发布元数据再注销租约. 反向读取才能覆盖两者的交接窗口.
        internal static async Task<bool> HasReferencesAsync(DbContext context, string id, BlobStorageType storage,
            string md5, CancellationToken token)
        {
            // 旧版文件复用可能保留调用方传入的混合大小写摘要, 租约和已发布记录都要核对.
            var options = storage == BlobStorageType.FileSystem
                ? new FindOptions { Collation = new Collation("en", strength: CollationStrength.Secondary) }
                : null;
            return await UploadLease.Collection(context).Find(x => x.Id != id && !x.Releasing &&
                       x.Storage == storage.Value && x.Md5 == md5, options).AnyAsync(token) ||
                   await context.Collection<BlobObject>().Find(x => x.Md5 == md5 && x.StorageType == storage, options).AnyAsync(token);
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
                if (ActiveCacheExpiry(this) is not { } expiry)
                    throw new FileNotFoundException("Cached files only available within 5 minutes.");
                var tempFilePath = CacheFiles.Published(DbContext, Id, expiry);
                if (!File.Exists(tempFilePath))
                {
                    throw new FileNotFoundException("Cached files only available within 5 minutes.");
                }

                var cachedStream = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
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
                dataStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize,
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
