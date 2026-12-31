using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Captcha.Abstractions;
using MediatX;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Captcha;

internal sealed record SendBusinessCaptcha(CaptchaPurpose Purpose, string Subject, string? Phone) : IRequest<Core.Captcha>;

internal sealed record CaptchaRoute(CaptchaPurpose Purpose, CaptchaProvider Provider)
{
    // Only authentication purposes can be requested through anonymous generateCaptcha.
    internal static CaptchaProvider? AuthenticationProvider(CaptchaPurpose purpose)
    {
        if (purpose == CaptchaPurpose.PasswordLogin) return CaptchaProvider.Image;
        if (purpose == CaptchaPurpose.PasswordReset || purpose == CaptchaPurpose.Register ||
            purpose == CaptchaPurpose.RegisterAndLinkLogin) return CaptchaProvider.Sms;
        return null;
    }
}

public static class BusinessCaptcha
{
    /// <summary>Register one server-side purpose in this host. The business operation owns its authorization and subject.</summary>
    public static IServiceCollection AddCaptchaPurpose(this IServiceCollection services, CaptchaPurpose purpose, CaptchaProvider provider)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        if (string.IsNullOrWhiteSpace(purpose.Value) || CaptchaRoute.AuthenticationProvider(purpose) != null)
            throw new ArgumentException("A distinct business purpose is required.", nameof(purpose));
        if (provider != CaptchaProvider.Image && provider != CaptchaProvider.Sms)
            throw new ArgumentException("Specify Image or Sms.", nameof(provider));
        if (services.Any(x => x.ServiceType == typeof(CaptchaRoute) && x.ImplementationInstance is CaptchaRoute route &&
            route.Purpose == purpose))
            throw new InvalidOperationException($"Captcha purpose '{purpose}' is already registered.");

        return services.AddSingleton(new CaptchaRoute(purpose, provider));
    }

    internal static CaptchaProvider? BusinessProvider(this IUnitOfWork work, CaptchaPurpose purpose)
        => work.ServiceProvider.GetServices<CaptchaRoute>().SingleOrDefault(x => x.Purpose == purpose)?.Provider;

    /// <summary>Bind to a server-derived subject. Only SMS requires a delivery phone number.</summary>
    public static Task<Core.Captcha> SendCaptchaAsync(this IUnitOfWork work, CaptchaPurpose purpose,
        string subject, string? phone = null, CancellationToken cancellationToken = default)
        => work.Request(new SendBusinessCaptcha(purpose, subject, phone), cancellationToken);
}
