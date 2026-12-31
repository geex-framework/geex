using HotChocolate;
using MediatX;
using GeexOrgGeex.Purchasing.Core.Entities;

namespace GeexOrgGeex.Purchasing.Core.Requests;

public sealed record PurchaseLineInput(string Description, decimal Quantity, decimal UnitPrice);

public sealed partial record CreatePurchaseOrderRequest
{
    public required PurchaseLineInput[] Lines { get; init; }
    public string[]? AttachmentIds { get; init; }
}

public sealed partial record EditPurchaseOrderRequest
{
    public Optional<PurchaseLineInput[]?> Lines { get; init; }
    public Optional<string[]?> AttachmentIds { get; init; }
}

public sealed record SubmitPurchaseOrderRequest(string Id, string Revision) : IRequest<PurchaseOrder>;
public sealed record WithdrawPurchaseOrderRequest(string Id, string Revision) : IRequest<PurchaseOrder>;
public sealed record ApprovePurchaseOrderRequest(string Id, string Revision) : IRequest<PurchaseOrder>;
public sealed record RejectPurchaseOrderRequest(string Id, string Revision) : IRequest<PurchaseOrder>;
