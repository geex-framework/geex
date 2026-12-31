using Geex.Extensions.Payments.Core.Entities;
using Geex.Migrations;
using MongoDB.Driver;

namespace Geex.Extensions.Payments.Core.Migrations;

public class _639330080519938554_payment_attempts : DbMigration
{
    public override long Number => 639330080519938554;

    public override async Task UpgradeAsync(IUnitOfWork uow)
    {
        var context = uow.DbContext;
        var payments = context.Collection<Payment>();
        var refunds = context.Collection<PaymentRefund>();
        var legacy = Builders<Payment>.Filter.Exists(x => x.RequestNo, false);
        // 按支付单汇总无法发现失去关联的退款. 在改写任何额度前从退款侧反查原单.
        using (var history = await refunds.Find(context.Session, Builders<PaymentRefund>.Filter.Empty,
                   new FindOptions { BatchSize = 500 })
                   .Project(x => new { x.PaymentId, x.ClientSn, x.TenantCode, x.RefundRequestNo }).ToCursorAsync())
        {
            while (await history.MoveNextAsync())
            {
                var rows = history.Current.ToArray();
                var ids = rows.Select(x => x.PaymentId).Distinct().ToArray();
                if (ids.Any(id => !global::MongoDB.Bson.ObjectId.TryParse(id, out _)))
                    throw new InvalidOperationException("历史退款的支付单 ID 无效, 请核账后重新执行迁移.");
                var originals = (await payments.Find(context.Session, Builders<Payment>.Filter.In(x => x.Id, ids))
                    .Project(x => new { x.Id, x.ClientSn, x.TenantCode }).ToListAsync()).ToDictionary(x => x.Id);
                foreach (var row in rows)
                    if (!originals.TryGetValue(row.PaymentId, out var original) || original.ClientSn != row.ClientSn ||
                        (original.TenantCode ?? "") != (row.TenantCode ?? ""))
                        throw new InvalidOperationException($"退款单 {row.RefundRequestNo} 的原支付关联异常, 请核账后重新执行迁移.");
            }
        }

        using var cursor = await payments.FindAsync(context.Session, legacy);
        while (await cursor.MoveNextAsync())
        {
            var batch = cursor.Current.ToArray();
            var ids = batch.Select(x => x.Id).ToArray();
            var rows = await refunds.Find(context.Session, Builders<PaymentRefund>.Filter.In(x => x.PaymentId, ids)).ToListAsync();
            var byPayment = rows.ToLookup(x => x.PaymentId);
            foreach (var payment in batch)
            {
                var history = byPayment[payment.Id].ToArray();
                var paid = history.Where(x => x.Status == PaymentRefundStatusEnum.Succeeded).Sum(x => x.Amount);
                var reserved = history.Where(x => x.IsOpen).Sum(x => x.Amount);
                if (paid + reserved > payment.Amount || history.Sum(x => x.Amount) < payment.RefundedAmount
                    || history.Any(x => x.Amount <= 0 || (x.TenantCode ?? "") != (payment.TenantCode ?? "")
                        || x.ClientSn != payment.ClientSn))
                    throw new InvalidOperationException($"支付单 {payment.ClientSn} 的历史金额或关联关系不一致, 请核账后重新执行迁移.");
                var update = Builders<Payment>.Update
                    .Set(x => x.RequestNo, payment.ClientSn)
                    .Set(x => x.RefundedAmount, paid)
                    .Set(x => x.ReservedRefundAmount, reserved)
                    .Set("PrepayTradeNo", payment.TradeNo);
                await payments.UpdateOneAsync(context.Session, legacy & Builders<Payment>.Filter.Eq(x => x.Id, payment.Id), update);
            }
        }

        // 仅在新的租户联合唯一索引已生效时替换旧版全局索引.
        using var indexes = await refunds.Indexes.ListAsync();
        var unique = (await indexes.ToListAsync()).Where(x => x.GetValue("unique", false).AsBoolean).ToArray();
        if (unique.Any(x => x["key"].AsBsonDocument.Names.SequenceEqual([nameof(PaymentRefund.TenantCode), nameof(PaymentRefund.RefundRequestNo)]))
            && unique.Any(x => x["name"] == "RefundRequestNo_1" && x["key"].AsBsonDocument.ElementCount == 1))
            await refunds.Indexes.DropOneAsync("RefundRequestNo_1");
    }
}
