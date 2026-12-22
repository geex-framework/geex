using MediatX;

namespace Geex.Extensions.Payments.Events;

/// <summary>本地尚未确认支付成功时收到渠道转入退款的状态, 无法据此判定退款金额或结果.</summary>
public record PaymentRefundReportedEvent(string ClientSn, string? BusinessOrderId) : IEvent;
