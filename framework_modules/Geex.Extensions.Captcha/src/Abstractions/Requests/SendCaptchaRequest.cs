using Geex.Extensions.Authentication;
using Geex.Gql.Types.Scalars;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Captcha.Abstractions.Requests;

public record SendCaptchaRequest : IRequest<Core.Captcha>
{
    public required CaptchaProvider CaptchaProvider { get; set; }
    /// <summary>可选：验证码用途。pims 旧调用不传时按 PasswordLogin 处理（登录图形验证码场景）。</summary>
    public CaptchaPurpose? Purpose { get; set; }
    public string? UserIdentifier { get; set; }

    [GraphQLType(typeof(ChinesePhoneNumberType))]
    public string? SmsCaptchaPhoneNumber { get; set; }

    internal string GetAuthenticationSubject()
    {
        if (Purpose == null)
        {
            // pims 旧契约：宿主未提供 Purpose（可空 schema）时按未绑定图片验证码或手机号短信验证码受理。
            if (CaptchaProvider == CaptchaProvider.Image) return UserIdentifier?.Trim() ?? "";
            if (CaptchaProvider == CaptchaProvider.Sms && UserIdentifier == null && ChinesePhoneNumberType.IsValid(SmsCaptchaPhoneNumber))
                return SmsCaptchaPhoneNumber!;
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: "登录图片验证码需要指定账号, 短信验证码需要指定有效手机号.");
        }
        var provider = CaptchaRoute.AuthenticationProvider(Purpose);
        if (provider == CaptchaProvider.Image && CaptchaProvider == provider &&
            !string.IsNullOrWhiteSpace(UserIdentifier) && SmsCaptchaPhoneNumber == null)
        {
            return UserIdentifier.Trim();
        }

        if (provider == CaptchaProvider.Sms && CaptchaProvider == provider && UserIdentifier == null &&
            ChinesePhoneNumberType.IsValid(SmsCaptchaPhoneNumber))
        {
            return SmsCaptchaPhoneNumber!;
        }

        throw new BusinessException(GeexExceptionType.ValidationFailed,
            message: "登录图片验证码需要指定账号, 短信验证码需要指定有效手机号.");
    }
}
