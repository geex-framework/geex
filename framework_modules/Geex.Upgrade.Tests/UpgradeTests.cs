using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace Geex.Upgrade.Tests;

public sealed class UpgradeTests
{
    [Fact]
    public async Task Default_tenant_owns_the_unique_keys_of_its_initial_users_and_organization()
    {
        var host = new UpgradeHost(Guid.NewGuid(), 5);
        Assert.Null((await host.StartAsync(Probe.OpenShift)).Rejection);
        var users = host.Database.GetCollection<BsonDocument>("User");
        foreach (var name in new[] { "admin", "user" })
        {
            var user = await users.Find(new BsonDocument("Username", name)).SingleAsync();
            Assert.Equal("default", user["TenantCode"].AsString);
            Assert.Equal("default", user["UsernameScope"].AsString);
        }
        var org = await host.Database.GetCollection<BsonDocument>("Org").Find(new BsonDocument("Code", "geex")).SingleAsync();
        Assert.Equal("default", org["TenantCode"].AsString);
        Assert.Equal("default", org["CodeScope"].AsString);

        // Re-open a database migrated by a previous build, including an older account without an index key.
        var history = host.Database.GetCollection<BsonDocument>("_migration_history_");
        Assert.Equal(1, (await history.DeleteOneAsync(new BsonDocument("Number", 639340000000000001L))).DeletedCount);
        var update = Builders<BsonDocument>.Update;
        await users.UpdateOneAsync(new BsonDocument("Username", "admin"), update.Set("UsernameScope", ""));
        await users.UpdateOneAsync(new BsonDocument("Username", "user"), update.Unset("UsernameScope"));
        var orgs = host.Database.GetCollection<BsonDocument>("Org");
        await orgs.UpdateOneAsync(new BsonDocument("_id", org["_id"]), update.Set("CodeScope", ""));
        Assert.Null((await host.StartAsync(Probe.ResumeShift)).Rejection);
        Assert.Equal("default", (await users.Find(new BsonDocument("Username", "admin")).SingleAsync())["UsernameScope"].AsString);
        Assert.False((await users.Find(new BsonDocument("Username", "user")).SingleAsync()).Contains("UsernameScope"));
        Assert.Equal("default", (await orgs.Find(new BsonDocument("_id", org["_id"])).SingleAsync())["CodeScope"].AsString);
    }

    [Theory]
    [InlineData("User", "用户", false, 1)]
    [InlineData("Role", "角色", true, 2)]
    [InlineData("MessageDistribution", "投递", false, 3)]
    public async Task Ownership_must_be_confirmed_before_serving_existing_records(
        string collection, string subject, bool missing, byte redisDatabase)
    {
        var host = new UpgradeHost(Guid.NewGuid(), redisDatabase);
        var original = await host.StartAsync(Probe.OpenShift);
        Assert.Null(original.Rejection);
        var shift = Assert.IsType<Shift>(original.Shift);
        Assert.Equal("夜班收货员", shift.Nickname);
        Assert.Equal("收货复核", shift.RoleName);
        Assert.Equal("夜班到货单", shift.Title);

        // Simulate a legacy row after the site has already completed the default-tenant migration.
        var records = host.Database.GetCollection<BsonDocument>(collection);
        var id = collection switch
        {
            "User" => shift.UserId,
            "Role" => shift.RoleId,
            "MessageDistribution" => shift.Delivery.Id,
            _ => throw new ArgumentOutOfRangeException(nameof(collection))
        };
        var key = new BsonDocument("_id", ObjectId.Parse(id));
        var update = Builders<BsonDocument>.Update;
        var damage = missing ? update.Unset("TenantCode") : update.Set("TenantCode", BsonNull.Value);
        Assert.Equal(1, (await records.UpdateOneAsync(key, damage)).ModifiedCount);

        var blocked = await host.StartAsync(Probe.ResumeShift);
        Assert.Contains(subject, blocked.Rejection);
        Assert.Contains("TenantCode", blocked.Rejection);
        var unchanged = await records.Find(key).SingleAsync();
        if (missing) Assert.False(unchanged.Contains("TenantCode"));
        else Assert.True(unchanged["TenantCode"].IsBsonNull);

        await records.UpdateOneAsync(key, update.Set("TenantCode", ""));
        Assert.Equal(original, await host.StartAsync(Probe.ResumeShift));
        Assert.Equal("", (await records.Find(key).SingleAsync())["TenantCode"].AsString);
    }

    [Fact]
    public async Task Reconciliation_restores_the_original_payment_and_only_reserves_unfinished_refunds_after_restart()
    {
        var host = new UpgradeHost(Guid.NewGuid(), 4);
        var db = host.Database;
        var payments = db.GetCollection<BsonDocument>("Payment");
        var refunds = db.GetCollection<BsonDocument>("PaymentRefund");
        var mock = db.GetCollection<BsonDocument>("MockPaymentRefund");
        var paymentId = ObjectId.GenerateNewId();
        const string clientSn = "DELIVERY-224";
        await payments.InsertOneAsync(new BsonDocument
        {
            { "_id", paymentId }, { "TenantCode", "" }, { "ClientSn", clientSn },
            { "TradeNo", "CARRIER-83" }, { "Status", "Succeeded" }, { "Subject", "旧库配送费" },
            { "Amount", new BsonDecimal128(100m) }, { "RefundedAmount", new BsonDecimal128(40m) }
        });
        foreach (var collection in new[] { refunds, mock })
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("RefundRequestNo"), new CreateIndexOptions { Unique = true }));

        BsonDocument Refund(string number, string status, decimal amount) => new()
        {
            { "_id", ObjectId.GenerateNewId() }, { "TenantCode", "" }, { "PaymentId", paymentId.ToString() },
            { "ClientSn", clientSn }, { "RefundRequestNo", number }, { "Status", status },
            { "Amount", new BsonDecimal128(amount) }
        };
        await refunds.InsertManyAsync([
            Refund("R-BOX", "Succeeded", 25.30m), Refund("R-LOADING", "Processing", 90.25m),
            Refund("R-WAIT", "Pending", 4.45m), Refund("R-REJECT", "Failed", 15m)
        ]);

        var refusal = await host.StartAsync(Probe.Reconcile);
        Assert.Contains(clientSn, refusal.Rejection);
        Assert.Contains("核账", refusal.Rejection);
        var unreconciled = await payments.Find(new BsonDocument("_id", paymentId)).SingleAsync();
        Assert.Equal(40m, unreconciled["RefundedAmount"].ToDecimal());
        Assert.False(unreconciled.Contains("RequestNo"));

        // The carrier's statement identifies a single overreported loading fee.
        await refunds.UpdateOneAsync(new BsonDocument("RefundRequestNo", "R-LOADING"),
            Builders<BsonDocument>.Update.Set("Amount", new BsonDecimal128(10.25m)));
        var loading = new BsonDocument("RefundRequestNo", "R-LOADING");
        await refunds.UpdateOneAsync(loading, Builders<BsonDocument>.Update.Set("PaymentId", ObjectId.GenerateNewId().ToString()));
        Assert.Contains("核账", (await host.StartAsync(Probe.Reconcile)).Rejection);
        Assert.False((await payments.Find(new BsonDocument("_id", paymentId)).SingleAsync()).Contains("RequestNo"));
        await refunds.UpdateOneAsync(loading, Builders<BsonDocument>.Update.Set("PaymentId", paymentId.ToString()));
        var expected = new Ledger(paymentId.ToString(), clientSn, clientSn, "CARRIER-83", 100m, 25.30m,
            14.70m, 60m, clientSn, 10.25m);
        Assert.Equal(new Receipt(null, expected), await host.StartAsync(Probe.Reconcile));
        Assert.Equal(new Receipt(null, expected), await host.StartAsync(Probe.Reconcile));
        Assert.Equal(4, await refunds.CountDocumentsAsync(new BsonDocument("PaymentId", paymentId.ToString())));

        await CheckRequestNumbers(payments, "TenantCode", "RequestNo", clientSn);
        await CheckRequestNumbers(refunds, "TenantCode", "RefundRequestNo", "R-BOX");
        await CheckRequestNumbers(mock, "PaymentClientSn", "RefundRequestNo", "R-BOX");
    }

    private static async Task CheckRequestNumbers(IMongoCollection<BsonDocument> collection,
        string scope, string field, string number)
    {
        BsonDocument Request(string owner)
        {
            var request = new BsonDocument { { scope, owner }, { field, number } };
            if (scope == "TenantCode") request["ClientSn"] = Guid.NewGuid().ToString("N");
            return request;
        }
        await collection.InsertOneAsync(Request("east"));
        await collection.InsertOneAsync(Request("west"));
        var error = await Assert.ThrowsAsync<MongoWriteException>(() => collection.InsertOneAsync(Request("east")));
        Assert.Equal(ServerErrorCategory.DuplicateKey, error.WriteError.Category);
    }
}
