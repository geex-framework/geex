using Geex.Extensions.AuditLogs;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Extensions.AuditLogs.Core.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Tests.FeatureTests;

public partial class SessionsTests
{
    private static AuditLog HistoricalLogin(DateTimeOffset time, string? userId, string ip, bool success = true) => new()
    {
        CreatedOn = time,
        OperationType = OperationType.Mutation,
        OperationName = "authenticate",
        LoginUserId = userId,
        LoginProvider = LoginProviderEnum.Local,
        ClientIp = ip,
        IsSuccess = success
    };

    [Fact]
    public async Task RetentionClearsMultipleBatchesWithoutDeletingRecentEntries()
    {
        var logs = DB.Collection<AuditLog>();
        var trace = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var expired = now.AddDays(-ScopedService.GetRequiredService<AuditLogsModuleOptions>().RetentionDays - 1);
        var rows = Enumerable.Range(0, 1026).Select(index =>
        {
            var row = HistoricalLogin(index == 0 ? now : expired, null, "192.0.2.1");
            row.TraceId = trace;
            if (index % 2 == 0) row.TenantCode = trace;
            return row;
        }).ToArray();
        await logs.InsertManyAsync(rows);

        var job = Assert.Single(RootService.GetServices<IHostedService>().OfType<AuditLogRetentionJob>());
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        await job.Run(RootService, CancellationToken.None);
        elapsed.Stop();
        var remaining = await logs.Find(x => x.TraceId == trace).ToListAsync();
        Assert.Equal(rows[0].Id, Assert.Single(remaining).Id);
        await TestExtensions.WriteBusinessEvidence(nameof(RetentionClearsMultipleBatchesWithoutDeletingRecentEntries),
            new { inserted = rows.Length, remaining = remaining.Count, elapsed.ElapsedMilliseconds });
    }

    [Fact]
    public async Task RolledBackLoginIsAuditedButDoesNotAppearInPersonalHistory()
    {
        var id = await CreateAccount();
        var token = await Login(id);
        using var employee = Client(token);
        using var anonymous = AnonymousClient;
        var operation = "rollback" + Guid.NewGuid().ToString("N");
        var (result, _) = await anonymous.PostGqlRequest($$"""
            mutation {{operation}}($id: String!, $password: String!) {
              first: authenticate(request: {userIdentifier: $id, password: $password}) { token }
              second: authenticate(request: {userIdentifier: $id, password: "incorrect"}) { token }
            }
            """, new { id, password = Password }, ignoreError: true);
        Assert.NotNull(result["errors"]);
        Assert.Equal(id, await CurrentUser(token));
        var attempts = await DB.Collection<AuditLog>().Find(x => x.OperationName == operation).ToListAsync();
        Assert.Equal([false, true], attempts.Select(x => x.IsSuccess).Order().ToArray());
        var (history, _) = await employee.PostGqlRequest("query { myRecentLogins { clientIp } }");
        Assert.Single(history["data"]!["myRecentLogins"]!.AsArray());
    }

    [Fact]
    public async Task RetentionRemovesExpiredLoginsFromBothAuditAndPersonalHistoryAcrossTenants()
    {
        var tenant = await CreateTenant();
        var owner = await CreateAccount(tenant);
        using var employee = Client(await Login(owner, tenant));
        using var auditor = SuperAdminClient;
        auditor.DefaultRequestHeaders.Add("__tenant", tenant);
        using var host = SuperAdminClient;
        var trace = Guid.NewGuid().ToString("N");
        var cutoff = DateTimeOffset.UtcNow.AddDays(-ScopedService.GetRequiredService<AuditLogsModuleOptions>().RetentionDays);
        var expired = HistoricalLogin(cutoff.AddHours(-1), owner, "192.0.2.61");
        var recent = HistoricalLogin(cutoff.AddHours(1), owner, "192.0.2.62");
        expired.TenantCode = recent.TenantCode = tenant;
        expired.TraceId = recent.TraceId = trace;
        var hostExpired = HistoricalLogin(cutoff.AddHours(-1), await CreateAccount(), "192.0.2.63");
        hostExpired.TraceId = Guid.NewGuid().ToString("N");
        await DB.Collection<AuditLog>().InsertManyAsync([expired, recent, hostExpired]);

        async Task<string[]> Audit(HttpClient client, string traceId)
        {
            var (result, _) = await client.PostGqlRequest("""
                query($traceId: String!) {
                    auditLogs(filter: { traceId: { eq: $traceId } }) { items { clientIp } }
                }
                """, new { traceId });
            Assert.Null(result["errors"]);
            return result["data"]!["auditLogs"]!["items"]!.AsArray()
                .Select(x => x!["clientIp"]!.GetValue<string>()).Order().ToArray();
        }

        async Task<string[]> History()
        {
            var (result, _) = await employee.PostGqlRequest("query { myRecentLogins { clientIp } }");
            Assert.Null(result["errors"]);
            return result["data"]!["myRecentLogins"]!.AsArray().Select(x => (string?)x!["clientIp"])
                .OfType<string>().Where(ip => ip.StartsWith("192.0.2.")).Order().ToArray();
        }

        var before = await History();
        Assert.Equal(["192.0.2.61", "192.0.2.62"], before);
        Assert.Equal(before, await Audit(auditor, trace));
        Assert.Equal(["192.0.2.63"], await Audit(host, hostExpired.TraceId));

        var job = Assert.Single(RootService.GetServices<IHostedService>().OfType<AuditLogRetentionJob>());
        await job.Run(RootService, CancellationToken.None);
        var retained = await History();
        Assert.Equal(["192.0.2.62"], retained);
        Assert.Equal(retained, await Audit(auditor, trace));
        Assert.Empty(await Audit(host, hostExpired.TraceId));
        await job.Run(RootService, CancellationToken.None);
        Assert.Equal(retained, await History());
        var audit = await Audit(auditor, trace);
        Assert.Equal(retained, audit);
        await TestExtensions.WriteBusinessEvidence(nameof(RetentionRemovesExpiredLoginsFromBothAuditAndPersonalHistoryAcrossTenants),
            new { tenant, owner, cutoff, before, retained, audit });
    }

    [Fact]
    public async Task RecentLoginsReturnTheLatestTwentySuccessfulSessionsOwnedByTheCaller()
    {
        var owner = await CreateAccount();
        var other = await CreateAccount();
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AuditLog SignIn(int minute, string? userId, bool success = true) =>
            HistoricalLogin(start.AddMinutes(minute), userId, $"192.0.2.{minute}", success);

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
