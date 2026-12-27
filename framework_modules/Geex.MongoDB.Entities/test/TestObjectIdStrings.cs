using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Gql;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using HotChocolate.Types.Pagination;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Shouldly;
using BsonDocument = MongoDB.Bson.BsonDocument;
using BsonObjectId = MongoDB.Bson.ObjectId;

namespace MongoDB.Entities.Tests;

[TestClass]
[DoNotParallelize]
public class TestObjectIdStrings
{
    private const string First = "aa0000000000000000000011";
    private const string Second = "aa0000000000000000000022";
    private const string Third = "bb0000000000000000000011";

    public interface IReferenceRow : IEntityBase
    {
        string Link { get; }
        string Text { get; }
    }

    public sealed class ReferenceRow : EntityBase<ReferenceRow>, IReferenceRow
    {
        [ObjectId]
        public string Link { get; set; } = "";
        public string Text { get; set; } = "";
    }

    [TestInitialize]
    public async Task Seed()
    {
        DB.InterfaceCache[typeof(IReferenceRow)] = BsonClassMap.LookupClassMap(typeof(ReferenceRow));
        var collection = DB.Collection<ReferenceRow>();
        var documents = collection.Database.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName);
        await documents.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await documents.InsertManyAsync([Row(Third, First), Row(First, Second), Row(Second, Third)]);

        static BsonDocument Row(string id, string link) => new()
        {
            { "_id", BsonObjectId.Parse(id) },
            { "Link", BsonObjectId.Parse(link) },
            { "Text", id.ToUpperInvariant() }
        };
    }

    [TestMethod]
    public async Task GraphQlFiltersObjectIdsBeforeCountingAndPaging()
    {
        using var db = new DbContext();
        var executor = await new ServiceCollection().AddGraphQLServer()
            .AddFiltering<GeexFilterConvention>()
            .AddType(new ObjectType<ReferenceRow>(type =>
            {
                type.BindFieldsExplicitly();
                type.Field(x => x.Id);
            }))
            .AddQueryType(type => type.Name("Query").Field("entries")
                .UseOffsetPaging<ObjectType<ReferenceRow>>(options: new PagingOptions { IncludeTotalCount = true })
                .UseFiltering<ReferenceRow>(fields =>
                {
                    fields.BindFieldsExplicitly();
                    fields.Field(x => x.Id);
                })
                .Resolve(_ => db.Query<ReferenceRow>().AsNoTracking().OrderBy(x => x.Id)))
            .BuildRequestExecutorAsync();
        var response = JsonNode.Parse((await executor.ExecuteAsync("""
            { entries(filter: { id: { startsWith: "aa" } }, skip: 1, take: 1) { totalCount items { id } } }
            """)).ToJson())!;
        response["errors"].ShouldBeNull(response.ToJsonString());
        var page = response["data"]!["entries"]!;
        page["totalCount"]!.GetValue<int>().ShouldBe(2);
        page["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(Second);
    }

    [TestMethod]
    public void InterfaceMembersSupportSubstringSearchAndSuffixes()
    {
        using var db = new DbContext();
        var rows = db.Query<IReferenceRow>().AsNoTracking();
        rows.Single(x => x.Id.Contains("0002")).Id.ShouldBe(Second);
        rows.Where(x => x.Link.EndsWith("11")).OrderBy(x => x.Id).Select(x => x.Id).ToList()
            .ShouldBe([Second, Third]);
        rows.Count(x => x.Id.EndsWith(".")).ShouldBe(0);
    }

    [TestMethod]
    public void StringProjectionsUseTheHexadecimalIdAndKeepTextCase()
    {
        using var db = new DbContext();
        var row = db.Query<ReferenceRow>().AsNoTracking().Where(x => x.Id == First)
            .Select(x => new
            {
                Size = x.Id.Length,
                Prefix = x.Link.Substring(0, 2),
                Position = x.Id.IndexOf("11"),
                Upper = x.Id.ToUpper(),
                Trimmed = x.Link.TrimStart('a'),
                Changed = x.Id.Replace("aa", "x"),
                Text = x.Text
            }).Single();
        row.Size.ShouldBe(24);
        row.Prefix.ShouldBe("aa");
        row.Position.ShouldBe(22);
        row.Upper.ShouldBe(First.ToUpperInvariant());
        row.Trimmed.ShouldBe(Second[2..]);
        row.Changed.ShouldBe("x" + First[2..]);
        row.Text.ShouldBe(First.ToUpperInvariant());
    }

    [TestMethod]
    public void ConcatenationUsesTextOnBothSidesOfAnObjectId()
    {
        using var db = new DbContext();
        db.Query<ReferenceRow>().AsNoTracking().Where(x => x.Id == First)
            .Select(x => x.Id + "/" + x.Link).Single().ShouldBe(First + "/" + Second);
    }

    [TestMethod]
    public void CompositeReferencesSplitIntoTheirOriginalIds()
    {
        using var db = new DbContext();
        var parts = db.Query<ReferenceRow>().AsNoTracking().Where(x => x.Id == First)
            .Select(x => (x.Id + "/" + x.Link).Split("/", StringSplitOptions.None)).Single();
        parts.ShouldBe([First, Second]);
    }

    [TestMethod]
    public void AProjectedLinkRetainsItsTextSemanticsAfterRenaming()
    {
        using var db = new DbContext();
        var links = db.Query<ReferenceRow>().AsNoTracking().Select(x => new { x.Text, Target = x.Link });
        var reference = links.Single(x => x.Target.StartsWith("bb"));
        reference.Text.ShouldBe(Second.ToUpperInvariant());
        reference.Target.ShouldBe(Third);
    }

    [TestMethod]
    public void ProjectedIdsCanBeFilteredAsStrings()
    {
        using var db = new DbContext();
        var ids = db.Query<ReferenceRow>().AsNoTracking().OrderBy(x => x.Id).Select(x => x.Id);
        ids.Where(id => id.StartsWith("aa")).ToList().ShouldBe([First, Second]);
    }

    [TestMethod]
    public void ComparingAnIdToAPrefixUsesTextOrdering()
    {
        using var db = new DbContext();
        var rows = db.Query<ReferenceRow>().AsNoTracking();
        rows.Count(x => string.CompareOrdinal(x.Id, "b") < 0).ShouldBe(2);
    }

    [TestMethod]
    public void EqualityMembershipSortingAndTextKeepTheirMappedValues()
    {
        using var db = new DbContext();
        var rows = db.Query<ReferenceRow>().AsNoTracking();
        rows.Single(x => x.Id == First).Link.ShouldBe(Second);
        var ids = new[] { Third, First };
        rows.Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).Select(x => x.Id).ToList()
            .ShouldBe([First, Third]);
        rows.Count(x => x.Text.StartsWith("AA")).ShouldBe(2);
        rows.Count(x => x.Text == First).ShouldBe(0);
    }
}
