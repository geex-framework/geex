using Geex.Extensions.Backups;
using Geex.Extensions.Backups.Core.Entities;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Entities;

namespace Geex.Tests.FeatureTests;

public sealed class BackupsApiTests(ExtensionTestApplicationFactory factory) : ExtensionTestsBase(factory)
{
    [Fact]
    public async Task QueryGrantOpensTheBackupListEvenWhenAutomaticBackupsAreOff()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var username = "backups_" + ObjectId.GenerateNewId();
        var user = work.Create(new CreateUserRequest { Username = username, Password = "Local-test-1" });
        await work.SaveChanges();

        // Historical records let the query run independently of the scheduler and archive storage.
        static Backup History(string database, int day) => BsonSerializer.Deserialize<Backup>(new BsonDocument
        {
            { "_id", ObjectId.GenerateNewId() }, { "DatabaseName", database },
            { "ScheduledAt", new DateTime(2024, 1, day, 0, 0, 0, DateTimeKind.Utc) },
            { "Source", "Manual" }, { "Status", "Failed" }
        });
        var latest = History(username, 2);
        await DB.Collection<Backup>().InsertManyAsync([History(username, 1), latest, History(username + "_other", 3)]);

        using var member = UserClient(username);
        var denied = new List<object>();
        await AssertDenied();
        await SaveUserPermissions(user.Id, BackupsPermission.Query);
        var (result, _) = await member.PostGqlRequest("""
            query($name: String!) {
              backupsEnabled
              backups(filter: { databaseName: { eq: $name } }, take: 1) { totalCount items { id databaseName } }
            }
            """, new { name = username });
        Assert.Null(result["errors"]);
        var data = result["data"]!;
        Assert.False(data["backupsEnabled"]!.GetValue<bool>());
        Assert.Equal(2, data["backups"]!["totalCount"]!.GetValue<int>());
        var item = Assert.Single(data["backups"]!["items"]!.AsArray())!;
        Assert.Equal(latest.Id, (string?)item["id"]);
        Assert.Equal(username, (string?)item["databaseName"]);

        await SaveUserPermissions(user.Id);
        await AssertDenied();
        await TestExtensions.WriteBusinessEvidence(nameof(QueryGrantOpensTheBackupListEvenWhenAutomaticBackupsAreOff),
            new { user.Id, database = username, take = 1, granted = data, denied });

        async Task AssertDenied()
        {
            foreach (var field in new[] { "backupsEnabled", "backups(take: 1) { totalCount }" })
            {
                var (response, _) = await member.PostGqlRequest($"query {{ probe: {field} }}", ignoreError: true);
                var error = Assert.Single(response["errors"]!.AsArray())!;
                var code = (string?)error["extensions"]!["code"];
                Assert.Equal("AUTH_NOT_AUTHORIZED", code);
                Assert.Null(response["data"]?["probe"]);
                denied.Add(new { field, code });
            }
        }
    }
}
