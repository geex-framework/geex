using System.Threading.Tasks;
using Geex.Extensions.Payments.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Payments.Gql;

// 人工同步必须回传选中记录. 后台对账仍可按租户和请求号定位.
[HotChocolate.GraphQLName(nameof(SyncPaymentRefundRequest))]
public sealed record ReviewedRefundSync(string RefundRequestNo, string ExpectedId);

public sealed class PaymentMutation : MutationExtension<PaymentMutation>
{
    private readonly IUnitOfWork _uow;

    public PaymentMutation(IUnitOfWork uow)
    {
        _uow = uow;
    }

    protected override void Configure(IObjectTypeDescriptor<PaymentMutation> descriptor)
    {
        descriptor.Field(x => x.CreatePayment(default!)).Authorize(PaymentsPermission.ProcessPayments);
        descriptor.Field(x => x.ClosePayment(default!)).Authorize(PaymentsPermission.ProcessPayments);
        descriptor.Field(x => x.RevokePayment(default!)).Authorize(PaymentsPermission.ProcessPayments);
        descriptor.Field(x => x.SyncPayment(default!)).Authorize(PaymentsPermission.ProcessPayments);
        descriptor.Field(x => x.CreatePaymentRefund(default!)).Authorize(PaymentsPermission.ProcessRefunds);
        descriptor.Field(x => x.SyncPaymentRefund(default!)).Authorize(PaymentsPermission.ProcessRefunds);
        descriptor.Field(x => x.ConfirmPaymentReview(default!)).Authorize(PaymentsPermission.ConfirmReview);
        base.Configure(descriptor);
    }

    public Task<IPayment> ConfirmPaymentReview(string clientSn)
        => _uow.Request(new ConfirmPaymentReviewRequest(clientSn));

    public async Task<CreatePaymentResult> CreatePayment(CreatePaymentRequest request)
        => await _uow.Request(request);

    public async Task<IPayment> ClosePayment(ClosePaymentRequest request)
        => await _uow.Request(request);

    public async Task<IPayment> RevokePayment(RevokePaymentRequest request)
        => await _uow.Request(request);

    public async Task<IPayment> SyncPayment(SyncPaymentRequest request)
        => await _uow.Request(request);

    public async Task<IPaymentRefund> CreatePaymentRefund(CreatePaymentRefundRequest request)
        => await _uow.Request(request);

    public Task<IPaymentRefund> SyncPaymentRefund(ReviewedRefundSync request)
    {
        if (string.IsNullOrWhiteSpace(request.ExpectedId))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请指定选中的退款记录.");
        return _uow.Request(new SyncPaymentRefundRequest(request.RefundRequestNo, request.ExpectedId));
    }
}
