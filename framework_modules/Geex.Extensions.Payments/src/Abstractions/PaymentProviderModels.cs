namespace Geex.Extensions.Payments;

public class PaymentPrepayResult
{
    internal PaymentStatusEnum? ConfirmedStatus { get; init; }
    internal string? FailureMessage { get; init; }
    public string OutTradeNo { get; set; } = string.Empty;
    public string? PrepayId { get; set; }
    public string? CodeUrl { get; set; }
    public string? TradeNo { get; set; }
}

public class PaymentQueryResult
{
    public PaymentStatusEnum Status { get; set; } = PaymentStatusEnum.Pending;
    public string? TransactionId { get; set; }
    public string? TradeNo { get; set; }
}

public class PaymentProviderResult
{
    public bool Success { get; set; }
    public string? TradeNo { get; set; }
    public string? Message { get; set; }
}

public class PaymentRefundResult
{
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
