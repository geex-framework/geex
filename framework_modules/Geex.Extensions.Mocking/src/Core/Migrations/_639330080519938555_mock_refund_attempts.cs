using Geex.Extensions.Mocking.Core.Entities;
using Geex.Migrations;
using MongoDB.Driver;

namespace Geex.Extensions.Mocking.Core.Migrations;

public class _639330080519938555_mock_refund_attempts : DbMigration
{
    public override long Number => 639330080519938555;

    public override async Task UpgradeAsync(IUnitOfWork uow)
    {
        var collection = uow.DbContext.Collection<MockPaymentRefund>();
        using var indexes = await collection.Indexes.ListAsync();
        var unique = (await indexes.ToListAsync()).Where(x => x.GetValue("unique", false).AsBoolean).ToArray();
        if (unique.Any(x => x["key"].AsBsonDocument.Names.SequenceEqual([nameof(MockPaymentRefund.PaymentClientSn), nameof(MockPaymentRefund.RefundRequestNo)]))
            && unique.Any(x => x["name"] == "RefundRequestNo_1" && x["key"].AsBsonDocument.ElementCount == 1))
            await collection.Indexes.DropOneAsync("RefundRequestNo_1");
    }
}
