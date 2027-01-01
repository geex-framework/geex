using System.Collections.Generic;
using HotChocolate;

namespace Geex.Extensions.ApprovalFlows.Requests;

/// <summary>最终表单值和审批结果在同一事务中提交.</summary>
public sealed record ApproveApprovalFlowNodeRequest
{
    /// <summary>当前审批人负责的活动节点 ID.</summary>
    public required string NodeId { get; init; }
    /// <summary>审批人核对的流程详情版本. 历史流程尚未生成版本时原样传入空字符串.</summary>
    public required string Revision { get; init; }
    /// <summary>未填写审批意见时传空字符串.</summary>
    public required string Message { get; init; }
    /// <summary>省略时沿用已保存的表单. 提供时传入完整表单, [] 表示清空, null 无效.</summary>
    public Optional<List<ApprovalFormValue>?> Values { get; init; }
}
