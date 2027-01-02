namespace Geex.Extensions.Captcha;

public class CaptchaModuleOptions : GeexModuleOptions
{
    /// <summary>pims 保留：旁路验证（开发/测试免真实短信发送，验证直接通过），V11 移除后恢复。</summary>
    public bool BypassValidation { get; set; }

    /// <summary>是否启用 Geex 原生短信验证码 60 秒发送冷却（默认开启）；宿主自带防刷或关闭防刷时可关闭。BypassValidation=true 时不占冷却锁。</summary>
    public bool EnableSmsCooldown { get; set; } = true;
}
