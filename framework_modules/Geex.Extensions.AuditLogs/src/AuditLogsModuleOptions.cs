namespace Geex.Extensions.AuditLogs
{
    public class AuditLogsModuleOptions : GeexModuleOptions
    {
        public AuditLevel DefaultAuditLevel { get; set; } = AuditLevel.None;
        public int RetentionDays { get; set; } = 365;
    }
}
