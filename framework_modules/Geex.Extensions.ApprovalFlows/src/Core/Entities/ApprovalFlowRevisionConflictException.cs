using System;
using Volo.Abp;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

/// <summary>保存审批时，其他写入已改变本次操作所依据的版本。</summary>
public sealed class ApprovalFlowRevisionConflictException : UserFriendlyException
{
    /// <param name="innerException">版本条件写入遇到的 MongoDB 写冲突（如有）。</param>
    public ApprovalFlowRevisionConflictException(Exception? innerException = null)
        : base("流程已被其他操作更新, 请刷新后重试.", innerException: innerException)
    {
    }
}
