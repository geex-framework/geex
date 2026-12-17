using Geex.Extensions.Authentication;
using Geex.Extensions.Captcha.Core.Handlers;
using Geex.Extensions.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.Captcha;

[DependsOn(typeof(MessagingModule))]
public class CaptchaModule : GeexModule<CaptchaModule, CaptchaModuleOptions>
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        base.ConfigureServices(context);
        if (ModuleOptions.Enabled)
        {
            context.Services.AddTransient<ICaptchaVerifier, CaptchaHandler>();
        }
    }
}
