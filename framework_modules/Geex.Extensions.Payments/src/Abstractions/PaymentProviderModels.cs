using Geex.Extensions.BackgroundJob;

namespace Geex.Extensions.Payments;

// 渠道只描述模拟回执. 保存渠道结果的工作单元负责在本次提交成功后调度.
internal sealed record ScheduledCallback(IFireAndForgetTask Task, TimeSpan Delay)
{
    internal void Register(IUnitOfWork work)
        => work.ScheduleFireAndForgetTask(Task, afterSaveChange: true, delay: Delay);
}

public class PaymentPrepayResult
{
    internal ScheduledCallback? Callback { get; init; }
    /// <summary>渠道已确认的支付状态. 仅拿到预支付凭据时留空.</summary>
    [HotChocolate.GraphQLIgnore]
    public PaymentStatusEnum? ConfirmedStatus { get; init; }
    public string OutTradeNo { get; set; } = string.Empty;
    public string? PrepayId { get; set; }
    public string? CodeUrl { get; set; }
    public string? TradeNo { get; set; }
}

public class PaymentQueryResult
{
    /// <summary>仅查单可声明. 渠道已确认原请求未送达且允许按原号再提交. 超时/查无结果/处理中均不构成确认.</summary>
    public bool ConfirmedNotDelivered { get; init; }
    /// <summary>本次查单明确确认尚未扣款, 允许到期任务向渠道申请关闭. 可与 ConfirmedNotDelivered 同时成立.</summary>
    public bool CanCancel { get; init; }
    public PaymentStatusEnum Status { get; set; } = PaymentStatusEnum.Pending;
    public string? TransactionId { get; set; }
    public string? TradeNo { get; set; }

    internal bool IsPendingWithoutReceipt => Status == PaymentStatusEnum.Pending && TransactionId == null && TradeNo == null;
}

public class PaymentProviderResult
{
    public bool Success { get; set; }
    /// <summary>渠道已确认拒绝本次关闭或撤销. 未确认结果和不匹配的回执均保留默认值.</summary>
    public bool ConfirmedRejected { get; init; }
    public string? TradeNo { get; set; }
    public string? Message { get; set; }
}

public class PaymentRefundResult
{
    internal ScheduledCallback? Callback { get; init; }
    /// <summary>仅查单可声明. 渠道已确认原请求未送达且允许按原号再提交. 超时/查无结果/处理中均不构成确认.</summary>
    public bool ConfirmedNotDelivered { get; init; }
    public required PaymentRefundStatusEnum Status { get; init; }
    public string? RefundTradeNo { get; init; }
    public string? TradeNo { get; init; }
}

public class PaymentCallbackResult
{
    public bool Success { get; set; }
    public string? ClientSn { get; set; }
    public string? TransactionId { get; set; }
    public string ResponseBody { get; set; } = "success";
    public string ContentType { get; set; } = "text/plain";
}

public class PaymentCreateContext
{
    public string? AuthCode { get; set; }
    public string? NotifyUrl { get; set; }
    public string? RefundNotifyUrl { get; set; }
}
