namespace Geex.Extensions.BackgroundJob;

public class BackgroundJobPermission : AppPermission<BackgroundJobPermission>
{
    public BackgroundJobPermission(string value) : base($"BackgroundJob_{value}") { }
    internal BackgroundJobPermission(string name, string value) : base(name, value) { }
    public static BackgroundJobPermission QueryJobStates { get; } = new("query_jobState");
}
