using Geex.Extensions.Authentication;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Mocking.Requests;
using Microsoft.Extensions.DependencyInjection;
using MediatX;
using Microsoft.AspNetCore.Http;
using QRCoder;

namespace Geex.Extensions.Mocking.Core.Handlers;

public class MockingHandler :
    IRequestHandler<CreateMockRuleRequest, MockRule>,
    IRequestHandler<CreateMockWechatAuthorizationRequest, MockWechatAuthorizationView>,
    IRequestHandler<ConfirmMockWechatAuthorizationRequest, MockWechatAuthorizationView>,
    IRequestHandler<GetMockWechatAuthorizationStatusRequest, MockWechatAuthorizationView>,
    IRequestHandler<GetMockWechatAuthorizeProfilesRequest, List<MockWechatProfileSummary>>
{
    private readonly IUnitOfWork _uow;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public MockingHandler(IUnitOfWork uow, IHttpContextAccessor httpContextAccessor)
    {
        _uow = uow;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>pims 旧契约：创建模拟规则（仅超管）。</summary>
    public async Task<MockRule> Handle(CreateMockRuleRequest request, CancellationToken cancellationToken)
    {
        if (!_uow.ServiceProvider.GetRequiredService<ICurrentUser>().IsSuperAdmin)
            throw new BusinessException(GeexExceptionType.Forbidden, message: "仅超级管理员可创建模拟规则.");
        var rule = _uow.Attach(new MockRule(request.Name, request.Target, request.Operation, request.Outcome,
            request.Match, request.Response, request.Priority, request.DelayMilliseconds, request.Enabled));
        await _uow.SaveChanges(cancellationToken);
        return rule;
    }

    public Task<MockWechatAuthorizationView> Handle(CreateMockWechatAuthorizationRequest request, CancellationToken cancellationToken)
    {
        var origin = ResolveOrigin();
        if (!IsSameOrigin(request.RedirectUri, origin))
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "RedirectUri must share the same origin as the current request.");
        }

        var token = MockRule.CreateOpaqueToken();
        var authorization = _uow.Attach(new MockWechatAuthorization(token, request.RedirectUri, origin, string.IsNullOrWhiteSpace(request.State) ? "WechatWeb" : request.State, DateTimeOffset.Now.AddMinutes(5)));
        var authorizeUrl = $"{origin}/mocking/wechat/authorize/{token}";
        return Task.FromResult(ToView(authorization, CreateQrSvg(authorizeUrl)));
    }

    public async Task<MockWechatAuthorizationView> Handle(ConfirmMockWechatAuthorizationRequest request, CancellationToken cancellationToken)
    {
        var authorization = await FindAuthorization(request.Token);
        var profile = MockWechatProfile.Find(_uow, request.ProfileId);
        if (!profile.Enabled)
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "Mock WeChat profile is disabled.");
        }

        authorization.Confirm(profile.Id);
        return ToView(authorization);
    }

    public Task<MockWechatAuthorizationView> Handle(GetMockWechatAuthorizationStatusRequest request, CancellationToken cancellationToken)
    {
        var authorization = _uow.Query<MockWechatAuthorization>().FirstOrDefault(x => x.Token == request.Token)
                            ?? throw new BusinessException(GeexExceptionType.NotFound, message: "Mock WeChat authorization not found.");
        authorization.RefreshExpiredStatus();
        return Task.FromResult(ToView(authorization));
    }

    public async Task<List<MockWechatProfileSummary>> Handle(GetMockWechatAuthorizeProfilesRequest request, CancellationToken cancellationToken)
    {
        var authorization = await FindAuthorization(request.Token);
        return _uow.Query<MockWechatProfile>()
            .Where(x => x.Enabled)
            .AsEnumerable()
            .Select(x => new MockWechatProfileSummary
            {
                Id = x.Id,
                OpenId = x.OpenId,
                Nickname = x.Nickname,
                Avatar = x.Avatar,
            })
            .ToList();
    }

    private Task<MockWechatAuthorization> FindAuthorization(string token)
    {
        var authorization = _uow.Query<MockWechatAuthorization>().FirstOrDefault(x => x.Token == token)
                            ?? throw new BusinessException(GeexExceptionType.NotFound, message: "Mock WeChat authorization not found.");
        authorization.EnsureUsableForAuthorize();
        return Task.FromResult(authorization);
    }

    private string ResolveOrigin()
    {
        var request = _httpContextAccessor.HttpContext?.Request
                      ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "HttpContext is required.");
        var origin = request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            return origin.TrimEnd('/');
        }

        return $"{request.Scheme}://{request.Host}".TrimEnd('/');
    }

    private static bool IsSameOrigin(string redirectUri, string origin)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var redirect))
        {
            return false;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        return string.Equals(redirect.Scheme, originUri.Scheme, StringComparison.OrdinalIgnoreCase)
               && string.Equals(redirect.Authority, originUri.Authority, StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateQrSvg(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var svg = new SvgQRCode(data);
        return svg.GetGraphic(5);
    }

    private static MockWechatAuthorizationView ToView(MockWechatAuthorization authorization, string? qrSvg = null)
        => new()
        {
            Token = authorization.Token,
            QrSvg = qrSvg,
            Status = authorization.Status,
            Code = authorization.Code,
            State = authorization.State,
            RedirectUri = authorization.RedirectUri,
            ExpiresAt = authorization.ExpiresAt,
            ProfileId = authorization.ProfileId,
        };
}
