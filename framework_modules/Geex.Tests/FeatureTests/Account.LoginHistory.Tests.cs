using Geex.Extensions.AuditLogs;
using Geex.Extensions.AuditLogs.Core.Entities;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Tests.FeatureTests;

public partial class SessionsTests
{
    [Fact]
    public async Task RecentLoginsReturnTheLatestTwentySuccessfulSessionsOwnedByTheCaller()
    {
        var owner = await CreateAccount();
        var other = await CreateAccount();
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AuditLog SignIn(int minute, string? userId, bool success = true) => new()
        {
            CreatedOn = start.AddMinutes(minute),
            OperationType = OperationType.Mutation,
            OperationName = "authenticate",
            LoginUserId = userId,
            LoginProvider = LoginProviderEnum.Local,
            ClientIp = $"192.0.2.{minute}",
            IsSuccess = success
        };

        var history = Enumerable.Range(1, 22).Select(i => SignIn(i, owner)).ToList();
        var legacy = SignIn(24, null);
        legacy.OperatorId = owner;
        var missingProvider = SignIn(25, owner);
        missingProvider.LoginProvider = null;
        // Insert historical rows directly so their original sign-in times and missing fields survive.
        await DB.Collection<AuditLog>().InsertManyAsync([
            .. history, SignIn(23, other), legacy, missingProvider, SignIn(26, owner, success: false)
        ]);

        using var client = Client(await Login(owner));
        var (result, _) = await client.PostGqlRequest("""
            query { myRecentLogins { signedInAt loginProvider clientIp } }
            """);
        Assert.Null(result["errors"]);
        var rows = result["data"]!["myRecentLogins"]!.AsArray();
        Assert.Equal(20, rows.Count);
        Assert.Equal("Local", (string?)rows[0]!["loginProvider"]);
        Assert.True(DateTimeOffset.Parse(rows[0]!["signedInAt"]!.GetValue<string>()) > start.AddMinutes(26));
        var previous = rows.Skip(1).Select(row => (
            DateTimeOffset.Parse(row!["signedInAt"]!.GetValue<string>()), (string?)row["clientIp"]));
        Assert.Equal(history.TakeLast(19).Reverse().Select(row => (row.CreatedOn, row.ClientIp)), previous);
        await TestExtensions.WriteBusinessEvidence(nameof(RecentLoginsReturnTheLatestTwentySuccessfulSessionsOwnedByTheCaller),
            new
            {
                owner, ownHistoricalRows = history.Count, expectedPrevious = history.TakeLast(19).Reverse().Select(row => row.CreatedOn),
                returned = rows.Select(row => new { at = row!["signedInAt"], provider = row["loginProvider"] })
            });
    }
}
