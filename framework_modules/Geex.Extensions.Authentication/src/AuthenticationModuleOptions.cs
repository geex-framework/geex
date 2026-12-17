namespace Geex.Extensions.Authentication
{
    public class AuthenticationModuleOptions : GeexModuleOptions
    {
        public string? ValidAudience { get; set; }
        public bool RequirePasswordLoginCaptcha { get; set; }
        public double TokenExpireInSeconds { get; set; } = 3600*4;
    }

    public class ExternalAuthOptions
    {
    }
}
