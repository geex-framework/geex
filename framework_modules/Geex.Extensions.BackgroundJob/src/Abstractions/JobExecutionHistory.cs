using System;

using Geex.Storage;

namespace Geex.Extensions.BackgroundJob.Gql.Types;

public partial class JobExecutionHistory : Entity<JobExecutionHistory>
{
    public string JobName { get; set; }

    /// <summary>任务分组取实现类的完整命名空间，如 Kufosoft.Framework.AI.Jobs。旧记录缺少此字段时为 null。</summary>
    public string? JobGroup { get; set; }
    public DateTimeOffset ExecutionStartTime { get; set; }
    public DateTimeOffset? ExecutionEndTime { get; set; }
    public bool IsSuccess { get; set; }
    public string? Message
    {
        get => IsSuccess ? field : FailureSummary(field);
        set;
    }

    // 存量记录可能包含完整调用堆栈, 查询和新记录写入都只取首行摘要.
    private static string? FailureSummary(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        const int maxLength = 500;
        var lineEnd = value.AsSpan().IndexOfAny('\r', '\n');
        var length = lineEnd < 0 ? value.Length : lineEnd;
        if (length <= maxLength) return value[..length];
        var end = maxLength - 3;
        if (char.IsHighSurrogate(value[end - 1])) end--;
        return value[..end] + "...";
    }
}
