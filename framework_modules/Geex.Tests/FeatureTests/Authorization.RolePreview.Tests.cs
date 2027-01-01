using System.Diagnostics;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Identity.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class AuthorizationChangesTests
{
    [Theory]
    [Trait("Category", "Performance")]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    public async Task RolePreviewCountsOnlyMembersWhoGainTheGrant(int count)
    {
        var (role, existing, _) = await CreateMember();
        await Authorize(existing, "User", QueryUsers);
        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var users = db.Collection<User>();
        var original = (await users.Find(user => user.Id == existing).SingleAsync()).ToBsonDocument();
        var records = Enumerable.Range(1, count - 1).Select(_ =>
        {
            var row = original.DeepClone().AsBsonDocument;
            row["_id"] = ObjectId.GenerateNewId();
            row["Username"] = "preview" + row["_id"];
            return row;
        }).ToArray();
        await users.Database.GetCollection<BsonDocument>(users.CollectionNamespace.CollectionName).InsertManyAsync(records);
        await db.Collection<CasbinRule>().InsertManyAsync(records.Select(row => new CasbinRule
        {
            PType = "g", V0 = row["_id"].AsObjectId.ToString(), V1 = role, CreatedOn = DateTimeOffset.UtcNow
        }));

        using var client = SuperAdminClient;
        var input = new { roleId = role, allowedPermissions = new[] { QueryUsers.Value } };
        var elapsed = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var timer = Stopwatch.StartNew();
            var (result, _) = await client.PostGqlRequest(Preview, input);
            elapsed.Add(timer.ElapsedMilliseconds);
            var preview = ReadPreview(result);
            preview.MemberCount.ShouldBe(count);
            preview.AffectedUsers.Count.ShouldBe(count - 1);
            preview.AffectedUsers.Any(user => user.Id == existing).ShouldBeFalse();
        }
        await TestExtensions.WriteBusinessEvidence(nameof(RolePreviewCountsOnlyMembersWhoGainTheGrant) + count,
            new { count, elapsedMilliseconds = elapsed });
    }
}
