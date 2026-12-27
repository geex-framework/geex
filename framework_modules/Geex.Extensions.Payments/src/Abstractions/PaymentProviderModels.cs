namespace Geex.Extensions.Payments;

public class PaymentPrepayResult
{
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
    /// <summary>渠道明确返回的状态. 仅 Rejected 表示未受理且可以释放预留.</summary>
    public PaymentRefundStatusEnum? Status { get; set; }
    public bool Success { get; set; }
    public string? RefundTradeNo { get; set; }
    public string? TradeNo { get; set; }
    public string? Message { get; set; }
}

public sealed class PaymentRefundSubmission(Func<CancellationToken, Task<PaymentRefundResult>> submit,
    string? fingerprint = null, IDisposable? resource = null) : IDisposable
{
    public string? Fingerprint { get; } = fingerprint;
    public Task<PaymentRefundResult> SendAsync(CancellationToken ct) => submit(ct);
    public void Dispose() => resource?.Dispose();
}

public class PaymentRefundQueryResult
{
    /// <summary>渠道确认原号不存在时返回本次查询对应商户和请求的指纹. 未确认时留空.</summary>
    public string? MissingSubmissionFingerprint { get; init; }
    public PaymentRefundStatusEnum Status { get; set; } = PaymentRefundStatusEnum.Pending;
    public string? RefundTradeNo { get; set; }
    public string? TradeNo { get; set; }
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
