using Geex.Extensions.Authentication;
using Geex.Extensions.Captcha.Core.Handlers;
using Geex.Extensions.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.Captcha;

[DependsOn(typeof(MessagingModule))]
public class CaptchaModule : GeexModule<CaptchaModule, CaptchaModuleOptions>
{
    protected override string ClientModuleName => ModuleDisplayName;

    protected override void ConfigureModuleServices(ServiceConfigurationContext context)
    {
        context.Services.AddTransient<ICaptchaVerifier, CaptchaHandler>();
    }
}
