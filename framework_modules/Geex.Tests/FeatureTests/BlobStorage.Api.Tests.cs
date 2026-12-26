using Geex.Extensions.BlobStorage;
using Geex.Extensions.BlobStorage.Core.Entities;
using MongoDB.Driver;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.BlobStorage.Requests;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;
using System.Text;
using HotChocolate.Types;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class BlobStorageApiTests : TestsBase
    {
        public BlobStorageApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task CombinedUploadKeepsOnlyCommittedFiles(bool rejectSecond, bool shared)
        {
            var bytes = Guid.NewGuid().ToByteArray();
            var name = Guid.NewGuid().ToString("N") + ".txt";
            var options = RootService.GetRequiredService<BlobStorageModuleOptions>();
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(bytes));
            var path = Path.Combine(options.FileSystemStoragePath, hash);
            string? id = null;
            if (shared)
            {
                using var seed = RootService.CreateScope();
                var writer = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var existing = await writer.Request(new CreateBlobObjectRequest
                {
                    File = new StreamFile("delivered.txt", () => new MemoryStream(bytes)),
                    StorageType = BlobStorageType.FileSystem
                });
                await writer.SaveChanges();
                id = existing.Id;
            }

            var secondId = ObjectId.GenerateNewId().ToString();
            var revision = "";
            if (!rejectSecond)
            {
                using var setup = RootService.CreateScope();
                var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var role = work.Attach(new Geex.Extensions.Identity.Core.Entities.Role("upload_" + secondId));
                secondId = role.Id;
                await work.SaveChanges();
                revision = role.Revision;
            }
            var query = """
                mutation Upload($file: Upload!, $role: String!, $revision: String!) {
                  first: createBlobObject(request: { file: $file, storageType: FileSystem }) { id }
                  second: updateRole(request: { id: $role, revision: $revision, name: "Uploaded" }) { id }
                }
                """;
            using var body = new MultipartFormDataContent();
            body.Add(new StringContent(JsonSerializer.Serialize(new { query, variables = new { file = (string?)null, role = secondId, revision } })), "operations");
            body.Add(new StringContent("""{"0":["variables.file"]}"""), "map");
            body.Add(new ByteArrayContent(bytes), "0", name);
            using (var client = SuperAdminClient)
            {
                client.DefaultRequestHeaders.Add("GraphQL-preflight", "1");
                using var response = await client.PostAsync(GqlEndpoint, body);
                var result = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                if (rejectSecond)
                    ((string?)result["errors"]?[0]?["path"]?[0]).ShouldBe("second", result.ToJsonString());
                else
                {
                    result["errors"].ShouldBeNull(result.ToJsonString());
                    id = (string?)result["data"]!["first"]!["id"];
                }
            }

            using var check = RootService.CreateScope();
            var rows = check.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<BlobObject>();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            // 回滚先删除待发布的元数据, 再核对共享引用并清理文件. 两者均须在同一时限内完成.
            while (rejectSecond && DateTime.UtcNow < deadline &&
                   (await rows.Find(x => x.FileName == name).AnyAsync() || (!shared && File.Exists(path))))
                await Task.Delay(25);
            (await rows.Find(x => x.FileName == name).AnyAsync()).ShouldBe(!rejectSecond);
            File.Exists(path).ShouldBe(!rejectSecond || shared);
            if (!rejectSecond || shared)
            {
                using var reader = SuperAdminClient;
                (await reader.GetByteArrayAsync(options.FileDownloadPath + "?fileId=" + id)).ShouldBe(bytes);
            }
        }

        [Fact]
        public async Task AbortedExplicitTransactionAfterAnInnerSaveDoesNotPublishOrOrphanFiles()
        {
            using var scope = RootService.CreateScope();
            var writer = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var bytes = Guid.NewGuid().ToByteArray();
            string id, path;
            await using (var tx = writer.StartExplicitTransaction())
            {
                var uploaded = await writer.Request(new CreateBlobObjectRequest
                {
                    File = new StreamFile("rollback.txt", () => new MemoryStream(bytes)),
                    StorageType = BlobStorageType.FileSystem
                });
                id = uploaded.Id;
                await writer.SaveChanges();
                path = uploaded.GetFilePath();
                File.Exists(path).ShouldBeTrue();
                (await writer.DbContext.Collection<BlobObject>().Find(x => x.Id == id && x.UploadPending != true).AnyAsync()).ShouldBeFalse();
            }
            (await writer.DbContext.Collection<BlobObject>().Find(x => x.Id == id).AnyAsync()).ShouldBeFalse();
            File.Exists(path).ShouldBeFalse();
        }

        [Fact]
        public async Task QueryBlobObjectsShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var query = """
                query {
                    blobObjects(skip: 0, take: 10) {
                        items { id fileName fileSize storageType url }
                        pageInfo { hasPreviousPage hasNextPage }
                        totalCount
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest( query);

            // Assert
            int totalCount = responseData["data"]["blobObjects"]["totalCount"].GetValue<int>();
            totalCount.ShouldBeGreaterThanOrEqualTo(0);
        }

        [Fact]
        public async Task FilterBlobObjectsByFileNameShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var targetFileName = $"specific_file_{ObjectId.GenerateNewId()}.txt";

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var testData = "test content for filtering";
                var fileBytes = Encoding.UTF8.GetBytes(testData);

                await setupUow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(targetFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.Db
                });
                await setupUow.SaveChanges();
            }

            var query = """
                query($fileName: String!) {
                    blobObjects(skip: 0, take: 10, filter: { fileName: { eq: $fileName } }) {
                        items { id fileName fileSize storageType }
                        totalCount
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest( query, new { fileName = targetFileName });

            // Assert
            var items = responseData["data"]["blobObjects"]["items"].AsArray();
            (items).Count.ShouldBeGreaterThan(0);

            foreach (var item in items)
            {
                ((string)item["fileName"]).ShouldBe(targetFileName);
            }
        }

        [Theory]
        [InlineData("FileSystem")]
        [InlineData("Db")]
        public async Task FailedMutationKeepsBlobMetadataAndContent(string storage)
        {
            var content = Encoding.UTF8.GetBytes("atomic-" + ObjectId.GenerateNewId());
            string id;
            using (var seed = RootService.CreateScope())
            {
                var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var original = await work.Request(new CreateBlobObjectRequest
                {
                    File = new StreamFile("atomic.txt", () => new MemoryStream(content)),
                    StorageType = storage == "Db" ? BlobStorageType.Db : BlobStorageType.FileSystem
                });
                await work.SaveChanges();
                id = original.Id;
            }
            using var admin = SuperAdminClient;
            var (result, _) = await admin.PostGqlRequest("""
                mutation($id: String!, $missing: String!) {
                  deleteBlobObject(ids: [$id])
                  stop: updateRole(request: { id: $missing, revision: "missing", name: "Missing" }) { id }
                }
                """, new { id, missing = ObjectId.GenerateNewId().ToString() }, ignoreError: true);
            result["errors"]![0]!["path"]![0]!.GetValue<string>().ShouldBe("stop");

            using var verify = RootService.CreateScope();
            var blob = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IBlobObject>().Single(x => x.Id == id);
            await using var stream = await blob.StreamFromStorage();
            using var actual = new MemoryStream();
            await stream.CopyToAsync(actual);
            actual.ToArray().ShouldBe(content);
        }

        [Fact]
        public async Task DeleteBlobObjectMutationShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var testFileName = $"deleteapi_{ObjectId.GenerateNewId()}.txt";
            string blobId;

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var testData = "API content to be deleted";
                var fileBytes = Encoding.UTF8.GetBytes(testData);

                var blob = await setupUow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.Db
                });
                await setupUow.SaveChanges();
                blobId = blob.Id;
            }

            var query = """
                mutation($blobId: String!) {
                    deleteBlobObject(ids: [$blobId])
                }
                """;

            // Act
            var (rejected, _) = await client.PostGqlRequest(query.Replace("[$blobId]", "[$blobId, \"000000000000000000000000\"]"),
                new { blobId }, ignoreError: true);
            rejected["errors"].ShouldNotBeNull();
            using (var check = RootService.CreateScope())
                check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IBlobObject>().Any(x => x.Id == blobId).ShouldBeTrue();
            var (responseData, _) = await client.PostGqlRequest(query, new { blobId });

            // Assert
            bool deleteResult = (bool)responseData["data"]["deleteBlobObject"];
            deleteResult.ShouldBeTrue();            // Verify the blob is actually deleted
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var deletedBlob = verifyUow.Query<IBlobObject>().FirstOrDefault(x => x.Id == blobId);
                deletedBlob.ShouldBeNull();
            }
        }

        [Fact]
        public async Task FilterBlobObjectsByStorageTypeShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var testFileName = $"storage_filter_test_{ObjectId.GenerateNewId()}.txt";

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var testData = "test content for storage type filtering";
                var fileBytes = Encoding.UTF8.GetBytes(testData);

                await setupUow.Request(new CreateBlobObjectRequest()
                {
                    File = new StreamFile(testFileName, () => new MemoryStream(fileBytes)),
                    StorageType = BlobStorageType.Db
                });
                await setupUow.SaveChanges();
            }

            var query = """
                query {
                    blobObjects(skip: 0, take: 10, filter: { storageType: { eq: Db } }) {
                        items { id fileName storageType }
                        totalCount
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest( query);

            // Assert
            var items = responseData["data"]["blobObjects"]["items"].AsArray();
            (items).Count.ShouldBeGreaterThan(0);

            foreach (var item in items)
            {
                ((string)item["storageType"]).ShouldBe("Db");
            }
        }
    }
}
