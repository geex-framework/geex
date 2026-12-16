using Geex.Extensions.Authentication;
using Geex.Gql.Types.Scalars;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Captcha.Abstractions.Requests;

public record SendCaptchaRequest : IRequest<Core.Captcha>
{
    public required CaptchaProvider CaptchaProvider { get; set; }
    public required CaptchaPurpose Purpose { get; set; }
    public string? UserIdentifier { get; set; }

    [GraphQLType(typeof(ChinesePhoneNumberType))]
    public string? SmsCaptchaPhoneNumber { get; set; }

    internal string GetSubject()
    {
        if (Purpose == CaptchaPurpose.PasswordLogin && CaptchaProvider == CaptchaProvider.Image &&
            !string.IsNullOrWhiteSpace(UserIdentifier) && SmsCaptchaPhoneNumber == null)
        {
            return UserIdentifier.Trim();
        }

        if ((Purpose == CaptchaPurpose.PasswordReset || Purpose == CaptchaPurpose.Register || Purpose == CaptchaPurpose.RegisterAndLinkLogin) &&
            CaptchaProvider == CaptchaProvider.Sms && UserIdentifier == null &&
            ChinesePhoneNumberType.IsValid(SmsCaptchaPhoneNumber))
        {
            return SmsCaptchaPhoneNumber!;
        }

        throw new BusinessException(GeexExceptionType.ValidationFailed,
            message: "登录图片验证码需要指定账号, 短信验证码需要指定有效手机号.");
    }
}
