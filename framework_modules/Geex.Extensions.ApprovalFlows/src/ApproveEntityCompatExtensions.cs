using System.Threading.Tasks;

namespace Geex.Extensions.ApprovalFlows;

/// <summary>
/// pims 兼容壳：V11 将 IApproveEntity 的状态方法收为 internal 默认接口方法后，
/// 外部程序集（PIMS/Framework）原有的 entity.Submit&lt;T&gt;() 等调用不可达实例方法，
/// 按 C# 重载决议回退到本扩展方法；本类与 internal 默认接口方法同程序集可直接转调，
/// 状态校验仍由 V11 ChangeStatus/ValidateTransition 完成，不绕状态机。
/// </summary>
public static class ApproveEntityCompatExtensions
{
    public static Task Submit<TEntity>(this IApproveEntity entity, string? remark = default)
        => ((IApproveEntity)entity).Submit<TEntity>(remark);

    public static Task Approve<TEntity>(this IApproveEntity entity, string? remark = default)
        => ((IApproveEntity)entity).Approve<TEntity>(remark);

    public static Task UnSubmit<TEntity>(this IApproveEntity entity, string? remark = default)
        => ((IApproveEntity)entity).UnSubmit<TEntity>(remark);

    public static Task UnApprove<TEntity>(this IApproveEntity entity, string? remark = default, bool backToSubmitted = false)
        => ((IApproveEntity)entity).UnApprove<TEntity>(remark, backToSubmitted);
}
