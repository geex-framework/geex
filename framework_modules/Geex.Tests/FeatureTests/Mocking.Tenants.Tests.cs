using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

public sealed partial class MockingApiTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreLoginCheckSynchronizesOnlyExternallyManagedTenants(bool external)
    {
        using var admin = SuperAdminClient;
        using var visitor = AnonymousClient;
        var code = "sync_" + ObjectId.GenerateNewId();
        var created = await Execute(admin, """
            mutation($request: CreateTenantRequest!) { createTenant(request: $request) { id name isEnabled } }
            """, new
        {
            request = new { code, name = "Local", externalInfo = external ? new { source = "initial" } : null }
        });
        Assert.True(created["isEnabled"]!.GetValue<bool>());

        var response = new { name = "Synchronized", isEnabled = false, externalInfo = new { source = "directory" } };
        await Execute(admin, """
            mutation($request: CreateMockRuleRequest!) { createMockRule(request: $request) { id } }
            """, new
        {
            request = new
            {
                name = code, target = "ExternalTenantSyncProvider", operation = "SyncAsync",
                match = new { code }, outcome = "Return", response
            }
        });

        var check = await Execute(visitor, """
            mutation($code: String!) { checkTenant(code: $code) { code name isEnabled } }
            """, new { code });
        Assert.Equal(code, (string?)check["code"]);
        Assert.Equal(external ? response.name : "Local", (string?)check["name"]);
        Assert.Equal(!external, check["isEnabled"]!.GetValue<bool>());

        var tenants = await Execute(admin, """
            query($code: String!) {
              tenants(filter: { code: { eq: $code } }) { items { id name isEnabled externalInfo } }
            }
            """, new { code });
        var stored = Assert.Single(tenants["items"]!.AsArray())!;
        Assert.Equal((string?)created["id"], (string?)stored["id"]);
        Assert.Equal((string?)check["name"], (string?)stored["name"]);
        Assert.Equal(check["isEnabled"]!.GetValue<bool>(), stored["isEnabled"]!.GetValue<bool>());
        if (external) Assert.Equal(response.externalInfo.source, (string?)stored["externalInfo"]!["source"]);
        else Assert.Null(stored["externalInfo"]);
        await TestExtensions.WriteBusinessEvidence(nameof(PreLoginCheckSynchronizesOnlyExternallyManagedTenants),
            new { external, created, response, anonymous = check, stored });
    }
}
