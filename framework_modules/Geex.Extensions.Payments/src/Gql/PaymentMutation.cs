using System.Threading.Tasks;
using Geex.Extensions.Payments.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Payments.Gql;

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

    public async Task<IPaymentRefund> SyncPaymentRefund(SyncPaymentRefundRequest request)
        => await _uow.Request(request);
}
