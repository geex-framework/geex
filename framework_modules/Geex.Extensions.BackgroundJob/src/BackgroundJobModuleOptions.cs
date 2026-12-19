using System.Collections.Generic;

namespace Geex.Extensions.BackgroundJob
{
    public class BackgroundJobModuleOptions : GeexModuleOptions
    {
        public Dictionary<string, string> JobConfigs { get; set; } = new Dictionary<string, string>();
        /// <summary>Suppress Cron jobs while retaining manual operations and the deferred task scheduler.</summary>
        public bool Disabled { get; set; }
        /// <summary>Indicates whether AddJob can register a scheduled task.</summary>
        public bool CronEnabled => Enabled && !Disabled;
    }
}
