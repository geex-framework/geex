using System.Threading.Tasks;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Captcha.Gql;

public sealed class CaptchaMutation : MutationExtension<CaptchaMutation>
{
    private readonly IUnitOfWork _uow;

    public CaptchaMutation(IUnitOfWork uow)
    {
        _uow = uow;
    }

    protected override void Configure(IObjectTypeDescriptor<CaptchaMutation> descriptor)
    {
        base.Configure(descriptor);
        descriptor.Field(x => x.GenerateCaptcha(default!)).RedactLogFields("code", "key").AllowAnonymous();
        // Geex 默认不暴露 validateCaptcha；pims 宿主在 Core.Module 的 Mutation 扩展里显式加回。
        descriptor.Ignore(x => x.ValidateCaptcha(default!));
    }

    public async Task<Core.Captcha> GenerateCaptcha(SendCaptchaRequest request) => await _uow.Request(request);

    /// <summary>pims 旧 GQL 契约：校验并消费验证码（小程序登录等场景）。</summary>
    public async Task<bool> ValidateCaptcha(ValidateCaptchaRequest request) => await _uow.Request(request);
}
