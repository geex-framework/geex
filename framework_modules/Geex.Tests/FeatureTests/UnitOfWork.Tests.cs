using Geex.Storage;
using Geex.Tests.FeatureTests.TestEntities;
using Geex.Validation;

using Microsoft.Extensions.DependencyInjection;

using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;

using Shouldly;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class UnitOfWorkTests : TestsBase
    {
        public UnitOfWorkTests(TestApplicationFactory factory) : base(factory)
        {
        }

        private sealed class ValidationSample : Entity<ValidationSample>
        {
            public string? Name { get; set; }
            internal List<CancellationToken> Checks { get; } = [];
            public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
            {
                Checks.Add(cancellation);
                return Task.FromResult(string.IsNullOrWhiteSpace(Name)
                    ? new ValidationResult("不能保存此样本") : ValidationResult.Success);
            }
        }

        private sealed class SampleOwner : Entity<SampleOwner>
        {
            public SampleOwner() => ConfigLazyQuery(x => x.Samples, sample => sample.Id == SampleId,
                owners => sample => owners.SelectList(x => x.SampleId).Contains(sample.Id));

            public string SampleId { get; set; } = "";
            public IQueryable<ValidationSample> Samples => LazyQuery(() => Samples);
        }

        [Fact]
        public async Task DeferredDeleteHidesTheRowFromQueriesAndLazyNavigationBeforeSave()
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.DbContext.SupportTransaction = false;
            var sample = work.Attach(new ValidationSample { Name = "待删除" });
            var owner = work.Attach(new SampleOwner { SampleId = sample.Id });
            await work.SaveChanges();

            (await sample.DeleteAsync()).ShouldBe(1);
            work.Query<ValidationSample>().Any(row => row.Id == sample.Id).ShouldBeFalse();
            owner.Samples.Any().ShouldBeFalse();
            global::MongoDB.Entities.DbContext context = work.DbContext;
            context.Query<ValidationSample>().AsNoTracking().Any(row => row.Id == sample.Id).ShouldBeFalse();
            var dynamicQuery = (IQueryable<ValidationSample>)context.Query(typeof(ValidationSample));
            dynamicQuery.Any(row => row.Id == sample.Id).ShouldBeFalse();

            await work.SaveChanges();
            using var read = RootService.CreateScope();
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ValidationSample>()
                .Any(row => row.Id == sample.Id).ShouldBeFalse();
        }

        [Fact]
        public async Task DeleteBatchRequiresEveryTrackedTargetToStillExist()
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var stale = work.Attach(new ValidationSample { Name = "已删除" });
            var retained = work.Attach(new ValidationSample { Name = "保留" });
            await work.SaveChanges();
            using (var other = RootService.CreateScope())
            {
                var writer = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await writer.DeleteAsync<ValidationSample>(stale.Id);
                await writer.SaveChanges();
            }
            await Should.ThrowAsync<BusinessException>(() => work.DeleteAsync<ValidationSample>([retained.Id, stale.Id]));
            await work.SaveChanges();
            using var check = RootService.CreateScope();
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ValidationSample>()
                .Any(x => x.Id == retained.Id).ShouldBeTrue();
        }

        [Theory]
        [InlineData("ids")]
        [InlineData("predicate")]
        [InlineData("entities")]
        public async Task DeleteBatchRequiresTransactionsBeforeDeferringMultipleDeletes(string entry)
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.DbContext.SupportTransaction = false;
            var first = work.Attach(new ValidationSample { Name = "一" });
            var second = work.Attach(new ValidationSample { Name = "二" });
            await work.SaveChanges();
            await Should.ThrowAsync<InvalidOperationException>(() => entry switch
            {
                "ids" => work.DeleteAsync<ValidationSample>([first.Id, second.Id]),
                "predicate" => work.DeleteAsync<ValidationSample>(x => x.Id == first.Id || x.Id == second.Id),
                _ => work.DbContext.DeleteAsync<ValidationSample>([first, second])
            });
            await work.SaveChanges();
            using var check = RootService.CreateScope();
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ValidationSample>()
                .Count(x => x.Id == first.Id || x.Id == second.Id).ShouldBe(2);
        }

        [Fact]
        public async Task DeleteBatchRequiresNoTransactionToDiscardDraftsAndDeleteOneRecord()
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.DbContext.SupportTransaction = false;
            var existing = work.Attach(new ValidationSample { Name = "已有" });
            await work.SaveChanges();
            var draft = work.Attach(new ValidationSample { Name = "草稿" });
            (await work.DeleteAsync<ValidationSample>([draft.Id, existing.Id, existing.Id])).ShouldBe(1);
            await work.SaveChanges();
            using var check = RootService.CreateScope();
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ValidationSample>()
                .Any(x => x.Id == existing.Id || x.Id == draft.Id).ShouldBeFalse();
        }

        [Fact]
        public async Task PreSaveCanCompleteAnAttachedEntity()
        {
            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var sample = work.Attach(new ValidationSample());
            sample.Checks.ShouldBeEmpty();
            work.PreSaveChanges += () =>
            {
                sample.Name = "补齐";
                return Task.CompletedTask;
            };
            await work.SaveChanges();
            sample.Checks.Count.ShouldBe(1);
            using var read = ScopedService.CreateScope();
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ValidationSample>()
                .Single(x => x.Id == sample.Id).Name.ShouldBe("补齐");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LateInvalidEditBlocksTrackedWritesAndDeletion(bool transactions)
        {
            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.DbContext.SupportTransaction = transactions;
            var existing = work.Attach(new ValidationSample { Name = "保留" });
            await work.SaveChanges();
            await existing.DeleteAsync();
            var sample = work.Attach(new ValidationSample { Name = "初始" });
            work.Attach(new FinalEdit { Edit = () => sample.Name = null });
            await Should.ThrowAsync<BusinessException>(() => work.SaveChanges());
            sample.Checks.Count.ShouldBe(1);

            using var check = ScopedService.CreateScope();
            var records = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ValidationSample>();
            records.Any(x => x.Id == existing.Id).ShouldBeTrue();
            records.Any(x => x.Id == sample.Id).ShouldBeFalse();
        }

        [Fact]
        public async Task ValidateUsesTheSaveTokenAndChecksTheFinalStateOnce()
        {
            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var source = new CancellationTokenSource();
            var sample = work.Attach(new ValidationSample());
            var failure = await Should.ThrowAsync<BusinessException>(() => work.SaveChanges(source.Token));
            failure.Message.ShouldContain("不能保存此样本");
            sample.Checks.Count.ShouldBe(1);
            sample.Checks.Single().ShouldBe(source.Token);
        }

        [Fact]
        public async Task ScopedService_ShouldHaveDifferentUnitOfWorkInstances()
        {
            // Arrange & Act & Assert
            using var scope1 = ScopedService.CreateScope();
            using var scope2 = ScopedService.CreateScope();

            var uow1 = scope1.ServiceProvider.GetService<IUnitOfWork>();
            var uow2 = scope2.ServiceProvider.GetService<IUnitOfWork>();

            uow1.GetHashCode().ShouldNotBeSameAs(uow2.GetHashCode());
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task OnlyTheOwningScopeCanCommitAnExplicitTransaction(bool commit, bool nested)
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var rows = DB.DefaultDb.GetCollection<BsonDocument>(nameof(OnlyTheOwningScopeCanCommitAnExplicitTransaction));
            var id = ObjectId.GenerateNewId();
            var match = Builders<BsonDocument>.Filter.Eq("_id", id);
            await using (work.StartExplicitTransaction())
            {
                await rows.InsertOneAsync(work.DbContext.Session, new BsonDocument("_id", id));
                if (nested) await work.StartExplicitTransaction().DisposeAsync();
                (await rows.CountDocumentsAsync(match)).ShouldBe(0);
                if (commit) await work.CommitExplicitTransaction();
            }
            work.IsInExplicitTransaction.ShouldBeFalse();
            (await rows.CountDocumentsAsync(match)).ShouldBe(commit ? 1 : 0);
        }

        [Fact]
        public async Task SessionTest()
        {
            var database = DB.DefaultDb;
            var collection = database.GetCollection<BsonDocument>(nameof(SessionTest));
            await database.DropCollectionAsync(collection.CollectionNamespace.CollectionName);
            using var session1 = await database.Client.StartSessionAsync(DbContext.DefaultSessionOptions);
            using var session2 = await database.Client.StartSessionAsync(DbContext.DefaultSessionOptions);
            session1.StartTransaction();
            await collection.InsertOneAsync(session1, new BsonDocument("_id", 1));
            var result1 = collection.Find(session1, new BsonDocument()).ToList();
            result1.Count.ShouldBe(1);
            var result2 = collection.Find(session2, new BsonDocument()).ToList();
            result2.Count.ShouldBe(0);
            await session1.CommitTransactionAsync();

            session2.StartTransaction();
            var result3 = collection.Find(session2, new BsonDocument()).ToList();
            result3.Count.ShouldBe(1);
            await session2.CommitTransactionAsync();
        }

        [Fact]
        public async Task UnitOfWorkShouldWork()
        {
            // Arrange
            var persisted = DB.DefaultDb.GetCollection<TestEntity>(nameof(TestEntity));
            await DB.DefaultDb.DropCollectionAsync(nameof(TestEntity));

            string entity1Id, entity2Id;

            // Act 1 - Create entities in separate scopes
            using (var scope1 = ScopedService.CreateScope())
            {
                var uow1 = scope1.ServiceProvider.GetService<IUnitOfWork>();
                var entity1 = uow1.Attach(new TestEntity()
                {
                    Name = "1",
                    Value = 1,
                    Data = new[] { 1 }
                });
                entity1Id = entity1.Id;

                uow1.Query<TestEntity>().Count().ShouldBe(1);
                await uow1.SaveChanges();
            }

            using (var scope2 = ScopedService.CreateScope())
            {
                var uow2 = scope2.ServiceProvider.GetService<IUnitOfWork>();
                var entity2 = uow2.Attach(new TestEntity()
                {
                    Name = "2",
                    Value = 2,
                    Data = new[] { 2 }
                });
                entity2Id = entity2.Id;

                uow2.Query<TestEntity>().Count().ShouldBe(2);
                // entity attached but not saved to db
                persisted.CountDocuments(FilterDefinition<TestEntity>.Empty).ShouldBe(1);
                await uow2.SaveChanges();
                // entity saved to db
                persisted.CountDocuments(FilterDefinition<TestEntity>.Empty).ShouldBe(2);
            }

            // Verify final state
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                verifyUow.Query<TestEntity>().Count().ShouldBe(2);
                persisted.CountDocuments(FilterDefinition<TestEntity>.Empty).ShouldBe(2);
            }

            // Cleanup
            await DB.DefaultDb.DropCollectionAsync(nameof(TestEntity));
        }
    }
}
