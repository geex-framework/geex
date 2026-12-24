using Geex;
using Geex.Extensions.Authentication;
using Geex.Extensions.BlobStorage;
using GeexOrgGeex.Purchasing.Core.Requests;
using GeexOrgGeex.Suppliers.Core.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace GeexOrgGeex.Purchasing.Core.Entities;

public enum PurchaseStatus { Draft, Submitted, Rejected, Approved }

public record PurchaseLine(string Description, decimal Quantity, decimal UnitPrice)
{
    public decimal Amount => decimal.Round(Quantity * UnitPrice, 2, MidpointRounding.AwayFromZero);
}

public partial class PurchaseOrder
{
    public PurchaseStatus Status { get; private set; }
    public string? SubmittedById { get; private set; }
    public string? DecidedById { get; private set; }
    public PurchaseLine[] Lines { get; private set; } = [];
    public string[] AttachmentIds { get; private set; } = [];
    public decimal Total => Lines.Sum(line => line.Amount);

    private void SetDetails(IUnitOfWork uow, string supplierId, PurchaseLineInput[]? lines, string[]? attachmentIds)
    {
        Require(uow.Query<Supplier>().Any(x => x.Id == supplierId), "请选择有效供应商.");
        Require(lines is { Length: > 0 } && lines.All(x => x.Quantity > 0 && x.UnitPrice > 0), "请至少添加一条数量和单价均大于零的明细.");
        var ids = attachmentIds?.Distinct().ToArray() ?? [];
        Require(ids.Length == 0 || uow.Query<IBlobObject>().Count(x => ids.Contains(x.Id)) == ids.Length, "附件不存在或无法访问.");
        Lines = lines!.Select(x => new PurchaseLine(x.Description, x.Quantity, x.UnitPrice)).ToArray();
        AttachmentIds = ids;
    }

    private void CheckEdit(EditPurchaseOrderRequest request)
    {
        Require(Status is PurchaseStatus.Draft or PurchaseStatus.Rejected, "当前状态不允许编辑.");
        if (!request.Lines.HasValue && !request.SupplierId.HasValue && !request.AttachmentIds.HasValue) return;
        var lines = request.Lines.HasValue
            ? request.Lines.Value
            : Lines.Select(x => new PurchaseLineInput(x.Description, x.Quantity, x.UnitPrice)).ToArray();
        SetDetails(Uow, request.SupplierId.HasValue ? request.SupplierId.Value! : SupplierId,
            lines, request.AttachmentIds.HasValue ? request.AttachmentIds.Value : AttachmentIds);
    }

    private string Actor => Uow.ServiceProvider.GetRequiredService<ICurrentUser>().UserId
        ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请先登录.");

    public void Submit(SubmitPurchaseOrderRequest request)
    {
        this.RequireRevision(request.Revision);
        Require(Status is PurchaseStatus.Draft or PurchaseStatus.Rejected, "仅草稿或已驳回订单可提交.");
        SubmittedById = Actor;
        DecidedById = null;
        Status = PurchaseStatus.Submitted;
    }

    public void Withdraw(WithdrawPurchaseOrderRequest request)
    {
        this.RequireRevision(request.Revision);
        Require(Status == PurchaseStatus.Submitted && Actor == SubmittedById, "仅发起人可在审批前撤回.");
        Status = PurchaseStatus.Draft;
    }

    public void Approve(ApprovePurchaseOrderRequest request) => Decide(request.Revision, PurchaseStatus.Approved);

    public void Reject(RejectPurchaseOrderRequest request) => Decide(request.Revision, PurchaseStatus.Rejected);

    private void Decide(string revision, PurchaseStatus result)
    {
        this.RequireRevision(revision);
        var actor = Actor;
        Require(Status == PurchaseStatus.Submitted && actor != SubmittedById, "仅其他审批人可以审批待审订单.");
        DecidedById = actor;
        Status = result;
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new BusinessException(GeexExceptionType.ValidationFailed, message: message);
    }
}
