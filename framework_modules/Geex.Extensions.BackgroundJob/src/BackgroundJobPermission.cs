namespace Geex.Extensions.BackgroundJob;

/// <summary>后台任务管理权限。</summary>
public class BackgroundJobPermission : AppPermission<BackgroundJobPermission>
{
    /// <inheritdoc/>
    public BackgroundJobPermission(string value) : base($"BackgroundJob_{value}")
    {
    }

    internal BackgroundJobPermission(string name, string value) : base(name, value)
    {
    }

    /// <summary>查看全量后台任务状态和执行历史。</summary>
    public static BackgroundJobPermission QueryJobStates { get; } = new("query_jobState");
}
