namespace Geex.Extensions.Captcha;

public class CaptchaModuleOptions : GeexModuleOptions
{
    /// <summary>pims 保留：旁路验证（开发/测试免真实短信发送，验证直接通过），V11 移除后恢复。</summary>
    public bool BypassValidation { get; set; }
}
