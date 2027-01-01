using Geex.Extensions.BlobStorage;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Extensions.BlobStorage.Requests;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;
using System.Diagnostics;
using System.Text;
using HotChocolate.Types;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class BlobStorageServiceTests : TestsBase
    {
        public BlobStorageServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task DbDeletionQueuesCleanupInsideTheMetadataTransaction(bool commit)
        {
            var bytes = Guid.NewGuid().ToByteArray();
            string id;
            using (var seed = ScopedService.CreateScope())
            {
                var uow = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
                id = (await uow.Request(new CreateBlobObjectRequest
                {
                    File = new StreamFile("transaction.txt", () => new MemoryStream(bytes)),
                    StorageType = BlobStorageType.Db
                })).Id;
                await uow.SaveChanges();
            }
            using var deleting = ScopedService.CreateScope();
            var work = deleting.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var database = work.DbContext.Collection<BlobObject>().Database;
            var jobs = database.GetCollection<BsonDocument>("BlobDbCleanup");
            var byId = new BsonDocument("BlobId", id);
            _ = work.StartExplicitTransaction();
            var blob = work.Query<BlobObject>().Single(x => x.Id == id);
            await blob.DeleteAsync();
            await work.SaveChanges();
            Assert.True(await jobs.Find(work.DbContext.Session, byId).AnyAsync());
            Assert.False(await jobs.Find(byId).AnyAsync());
            if (commit) await work.CommitExplicitTransaction();
            else await work.DbContext.AbortTransactionAsync();

            using var verify = ScopedService.CreateScope();
            var reader = verify.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.False(await jobs.Find(byId).AnyAsync());
            Assert.Equal(!commit, reader.Query<BlobObject>().Any(x => x.Id == id));
            Assert.Equal(!commit, await reader.DbContext.Collection<DbFile>().Find(x => x.Md5 == blob.Md5).AnyAsync());
        }

        [Fact]
        public async Task ReusingDbContentDuringTheLastDeletionSurvivesCommit()
        {
            var bytes = Guid.NewGuid().ToByteArray();
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(bytes));
            async Task<string> Upload(string name)
            {
                using var scope = ScopedService.CreateScope();
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var blob = await work.Request(new CreateBlobObjectRequest
                {
                    File = new StreamFile(name, () => new MemoryStream(bytes), bytes.Length, "text/plain"),
                    StorageType = BlobStorageType.Db, Md5 = digest
                });
                await work.SaveChanges();
                return blob.Id;
            }

            var first = await Upload("original.txt");
            using var deleting = ScopedService.CreateScope();
            var request = deleting.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.True(request.DbContext.SupportTransaction);
            request.DbContext.Session.StartTransaction();
            await request.Query<BlobObject>().Single(x => x.Id == first).DeleteAsync();

            var second = await Upload("another.txt");
            Assert.NotEqual(first, second);
            await request.SaveChanges();

            using var reader = ScopedService.CreateScope();
            var work = reader.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.False(work.Query<BlobObject>().Any(x => x.Id == first));
            var current = work.Query<BlobObject>().Single(x => x.Id == second);
            await using var content = await current.StreamFromStorage();
            using var actual = new MemoryStream();
            await content.CopyToAsync(actual);
            Assert.Equal(bytes, actual.ToArray());
        }

        [Fact]
        public async Task MemoryFileUploadShouldWork()
        {
            // Arrange
            var dateTime = DateTime.Now;
            var data = new byte[1024 * 2048];
            Array.Fill<byte>(data, 1);
            string blobId;

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var blob = await uow.Request(new CreateBlobObjectRequest() { File = new StreamFile($"{dateTime}.txt", () => new MemoryStream(data)), StorageType = BlobStorageType.Db });
                await uow.SaveChanges();
                blobId = blob.Id;
            }

            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var file = verifyUow.Query<IBlobObject>().GetById(blobId);
                await using var dataStream = await file.StreamFromStorage();
                dataStream.Length.ShouldBe(data.Length);
                file.FileSize.ShouldBe(data.Length);
            }
        }

        [Fact]
        public async Task CreateBlobObjectServiceShouldWork()
        {
            // Arrange
            var testFileName = $"test_{ObjectId.GenerateNewId()}.txt";
            var testData = "test file content for blob storage";
            var fileBytes = Encoding.UTF8.GetBytes(testData);
            var md5Hash = System.Security.Cryptography.MD5.HashData(fileBytes);
            var md5String = Convert.ToHexString(md5Hash).ToLower();

            // Act
            IBlobObject blob;
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                blob = await uow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.Db,
                    Md5 = md5String
                });
                await uow.SaveChanges();
            }

            // Assert
            blob.ShouldNotBeNull();
            blob.FileName.ShouldBe(testFileName);
            blob.FileSize.ShouldBe(fileBytes.Length);
            blob.Md5.ShouldBe(md5String);
            blob.StorageType.ShouldBe(BlobStorageType.Db);
        }

        [Fact]
        public async Task DeleteBlobObjectServiceShouldWork()
        {
            // Arrange
            var testFileName = $"delete_test_{ObjectId.GenerateNewId()}.txt";
            var testData = "content to be deleted";
            var fileBytes = Encoding.UTF8.GetBytes(testData);
            string blobId;

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var blob = await uow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.Db
                });
                await uow.SaveChanges();
                blobId = blob.Id;
            }

            // Act
            using (var deleteScope = ScopedService.CreateScope())
            {
                var deleteUow = deleteScope.ServiceProvider.GetService<IUnitOfWork>();
                await deleteUow.DeleteAsync<BlobObject>([blobId]);
                await deleteUow.SaveChanges();
            }

            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var deletedBlob = verifyUow.Query<IBlobObject>().FirstOrDefault(x => x.Id == blobId);
                deletedBlob.ShouldBeNull();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AbandonedUppercaseDigestKeepsOriginalFile(bool legacyReference)
        {
            var bytes = Guid.NewGuid().ToByteArray();
            var request = new CreateBlobObjectRequest
            {
                File = new StreamFile("original.bin", () => new MemoryStream(bytes)),
                StorageType = BlobStorageType.FileSystem
            };
            IBlobObject original;
            using (var scope = ScopedService.CreateScope())
            {
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                original = await work.Request(request);
                await work.SaveChanges();
                if (legacyReference)
                    await work.DbContext.Collection<BlobObject>().UpdateOneAsync(x => x.Id == original.Id,
                        Builders<BlobObject>.Update.Set(x => x.Md5, original.Md5!.ToUpperInvariant()));
            }

            IBlobObject abandoned;
            await using (var scope = ScopedService.CreateAsyncScope())
            {
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                abandoned = await work.Request(request with { Md5 = original.Md5!.ToUpperInvariant() });
            }
            using var read = ScopedService.CreateScope();
            var reader = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var file = reader.Query<IBlobObject>().GetById(original.Id)!;
            await using var stream = await file.StreamFromStorage();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            copy.ToArray().ShouldBe(bytes);
            abandoned.Md5.ShouldBe(original.Md5);
            reader.Query<BlobObject>().Any(x => x.Id == abandoned.Id).ShouldBeFalse();
        }

        [Fact]
        public async Task FileSystemStorageTypeShouldWork()
        {
            // Arrange
            var testFileName = $"filesystem_test_{ObjectId.GenerateNewId()}.txt";
            var testData = "test content for filesystem storage";
            var fileBytes = Encoding.UTF8.GetBytes(testData);
            string blobId;

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var blob = await uow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.FileSystem
                });
                await uow.SaveChanges();
                blobId = blob.Id;
            }

            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var file = verifyUow.Query<IBlobObject>().GetById(blobId);
                file.ShouldNotBeNull();
                file.StorageType.ShouldBe(BlobStorageType.FileSystem);
                file.FileSize.ShouldBe(fileBytes.Length);

                // Verify we can read the content back
                var dataStream = await file.StreamFromStorage();
                dataStream.Length.ShouldBe(fileBytes.Length);
            }
        }

        [Fact]
        public async Task BlobObjectUrlShouldBeGenerated()
        {
            // Arrange
            var testFileName = $"url_test_{ObjectId.GenerateNewId()}.txt";
            var testData = "test content for url generation";
            var fileBytes = Encoding.UTF8.GetBytes(testData);

            string blobId;
            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var blob = await uow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.Db
                });
                blobId = blob.Id;
                await uow.SaveChanges();
            }

            // Assert
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var blob = uow.Query<IBlobObject>().First(x=>x.Id == blobId);
                blob.Url.ShouldNotBeNullOrEmpty();
                blob.Url.ShouldContain(blob.Id);
                blob.Url.ShouldContain("/download");
            }
        }

        [Fact]
        public async Task LargeFileUploadShouldWork() => await UploadAndVerifyLargeFile();

        [Fact]
        [Trait("Category", "Performance")]
        public async Task LargeFileUploadShouldMeetTimeBudget()
        {
            var elapsed = await UploadAndVerifyLargeFile();
            elapsed.ShouldBeLessThan(3000);
        }

        private async Task<long> UploadAndVerifyLargeFile()
        {
            // Arrange
            var testFileName = $"large_file_{ObjectId.GenerateNewId()}.txt";
            // Create a larger file (128MB)
            var largeData = new byte[128 * 1024 * 1024];
            Array.Fill<byte>(largeData, 42);
            string blobId;

            var st = Stopwatch.StartNew();

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var blob = await uow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(largeData)),
                    StorageType = BlobStorageType.Db
                });
                await uow.SaveChanges();
                blobId = blob.Id;
            }

            st.Stop();
            var uploadTimeCost = st.ElapsedMilliseconds;
            Debug.WriteLine($"Large file upload took: {uploadTimeCost} ms");

            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var file = verifyUow.Query<IBlobObject>().GetById(blobId);
                file.ShouldNotBeNull();
                file.FileSize.ShouldBe(largeData.Length);

                // Verify we can read the content back
                var dataStream = await file.StreamFromStorage();
                dataStream.Length.ShouldBe(largeData.Length);
            }
            return uploadTimeCost;
        }
    }
}
