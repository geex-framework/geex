using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;
using Shouldly;

namespace MongoDB.Entities.Tests
{
    [TestClass]
    public class TestInterceptors
    {
        [TestMethod]
        public async Task A_revision_only_entity_is_protected_without_exposing_a_save_callback()
        {
            var callbacks = typeof(RevisionOnlyNote).GetInterfaces().SelectMany(contract => contract.GetMethods())
                .Where(method => method.Name == nameof(ISaveIntercepted.InterceptOnSave));
            callbacks.ShouldBeEmpty();

            using var first = new DbContext();
            var note = first.Attach(new RevisionOnlyNote { Name = "original" });
            await first.SaveChanges();
            using var second = new DbContext();
            var stale = second.Query<RevisionOnlyNote>().Single(x => x.Id == note.Id);
            var expected = stale.Revision;
            expected.ShouldNotBeNullOrEmpty();
            note.Name = "winner";
            await first.SaveChanges();
            note.Revision.ShouldNotBe(expected);
            stale.Name = "stale";
            var conflict = await Should.ThrowAsync<RevisionConflictException>(() => second.SaveChanges());
            conflict.ExpectedRevision.ShouldBe(expected);
            (await first.Collection<RevisionOnlyNote>().Find(x => x.Id == note.Id).SingleAsync()).Name.ShouldBe("winner");
        }

        [TestMethod]
        public async Task save_interceptors_should_work()
        {
             var dbContext = new DbContext();
            await dbContext.DeleteTypedAsync<InterceptedAndFiltered>();
            await dbContext.SaveChanges();
            dbContext.Dispose();
            dbContext = new DbContext();
            var testEntity = new InterceptedAndFiltered()
            {
                Value = 0
            };
            dbContext.Attach(testEntity);
            await testEntity.SaveAsync();
            testEntity.Value.ShouldBe(2);
            await dbContext.SaveChanges();
            testEntity.Value.ShouldBe(3);
            dbContext = new DbContext();
            testEntity = dbContext.Query<InterceptedAndFiltered>().FirstOrDefault(x => x.Id == testEntity.Id);
            testEntity.Value.ShouldBe(4);
        }

        [TestMethod]
        public async Task attach_interceptors_should_work()
        {
            var dbContext = new DbContext();
            await dbContext.DeleteTypedAsync<InterceptedAndFiltered>();
            await dbContext.SaveChanges();
            dbContext.Dispose();
            dbContext = new DbContext();
            var testEntity = new InterceptedAndFiltered()
            {
                Value = 0
            };
            dbContext.Attach(testEntity);
            testEntity.Value.ShouldBe(1);
            await dbContext.SaveChanges();
            testEntity.Value.ShouldBe(2);
            dbContext = new DbContext();
            testEntity = dbContext.Query<InterceptedAndFiltered>().FirstOrDefault(x => x.Id == testEntity.Id);
            testEntity.Value.ShouldBe(3);
        }
    }

    public class RevisionOnlyNote : EntityBase<RevisionOnlyNote>, IRevisioned
    {
        public string Revision { get; set; } = "";
        public string Name { get; set; } = "";
    }
}
