using System;
using System.Threading.Tasks;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Storage;
using MediatX;

namespace Geex.Extensions.ApprovalFlows;

public enum DirectApprovalAction { Submit, Approve, UnSubmit, UnApprove }

public interface IApproveEntity : IEntity
{
    ApproveStatus ApproveStatus { get; protected set; }
    string? ApproveRemark { get; protected set; }
    bool Submittable { get; }

    internal void ValidateTransition(DirectApprovalAction action)
    {
        var error = action switch
        {
            DirectApprovalAction.Submit when ApproveStatus != ApproveStatus.Default || !Submittable => "不满足上报条件.",
            DirectApprovalAction.Approve when ApproveStatus != ApproveStatus.Submitted => "不满足审批条件.",
            DirectApprovalAction.UnSubmit when ApproveStatus != ApproveStatus.Submitted => "仅已上报的记录可以撤回.",
            DirectApprovalAction.UnApprove when ApproveStatus != ApproveStatus.Approved => "仅已审批的记录可以反审批.",
            _ => null
        };
        if (error != null) throw new BusinessException(GeexExceptionType.ValidationFailed, message: error);
    }

    internal Task Submit<TEntity>(string? remark = default)
        => ChangeStatus(DirectApprovalAction.Submit, remark, new EntitySubmittedEvent<TEntity>(this));

    internal Task Approve<TEntity>(string? remark = default)
        => ChangeStatus(DirectApprovalAction.Approve, remark, new EntityApprovedEvent<TEntity>(this));

    internal Task UnSubmit<TEntity>(string? remark = default)
        => ChangeStatus(DirectApprovalAction.UnSubmit, remark, new EntityUnSubmittedEvent<TEntity>(this));

    internal Task UnApprove<TEntity>(string? remark = default, bool backToSubmitted = false)
        => ChangeStatus(DirectApprovalAction.UnApprove, remark, new EntityUnApprovedEvent<TEntity>(this), backToSubmitted);

    // 节点流程在运行时才知道关联实体类型.
    internal Task Submit(Type entityType, string? remark = default)
        => ChangeStatus(DirectApprovalAction.Submit, remark, Notification(typeof(EntitySubmittedEvent<>), entityType));

    internal Task Approve(Type entityType, string? remark = default)
        => ChangeStatus(DirectApprovalAction.Approve, remark, Notification(typeof(EntityApprovedEvent<>), entityType));

    internal Task UnSubmit(Type entityType, string? remark = default)
        => ChangeStatus(DirectApprovalAction.UnSubmit, remark, Notification(typeof(EntityUnSubmittedEvent<>), entityType));

    private IEvent Notification(Type notification, Type entityType)
        => (IEvent)Activator.CreateInstance(notification.MakeGenericType(entityType), this)!;

    private Task ChangeStatus(DirectApprovalAction action, string? remark, IEvent notification, bool backToSubmitted = false)
    {
        ValidateTransition(action);
        ApproveStatus = action switch
        {
            DirectApprovalAction.Submit => ApproveStatus.Submitted,
            DirectApprovalAction.Approve => ApproveStatus.Approved,
            DirectApprovalAction.UnApprove when backToSubmitted => ApproveStatus.Submitted,
            _ => ApproveStatus.Default
        };
        ApproveRemark = remark;
        AddDomainEvent(notification);
        return Task.CompletedTask;
    }
}
