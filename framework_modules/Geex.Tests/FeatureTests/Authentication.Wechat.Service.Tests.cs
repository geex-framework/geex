using System.Security.Claims;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class AuthenticationWechatServiceTests : TestsBase
    {
        public AuthenticationWechatServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task WechatWeb_Resolve_WhenUnlinked_ShouldReturnUserLoginLinkToken()
        {
            var openId = $"wx_openid_{ObjectId.GenerateNewId()}";
            var code = FakeWechatApiClient.RegisterWeb(openId);
            var userCountBefore = 0;

            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            userCountBefore = uow.Query<User>().Count();
            var result = await uow.Request(new ResolveLoginRequest
            {
                LoginProvider = WechatLoginProviders.WechatWeb,
                Code = code,
            });

            result.IsLinked.ShouldBeFalse();
            result.UserLoginLinkToken.ShouldNotBeNullOrWhiteSpace();
            result.DisplayName.ShouldBe($"wx_{openId}");
            uow.Query<User>().Count().ShouldBe(userCountBefore);
        }

        [Fact]
        public async Task WechatMiniProgram_Resolve_WhenUnlinked_ShouldReturnUserLoginLinkToken()
        {
            var openId = $"mp_openid_{ObjectId.GenerateNewId()}";
            var code = FakeWechatApiClient.RegisterMiniProgram(openId);

            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new ResolveLoginRequest
            {
                LoginProvider = WechatLoginProviders.WechatMiniProgram,
                Code = code,
            });

            result.IsLinked.ShouldBeFalse();
            result.UserLoginLinkToken.ShouldNotBeNullOrWhiteSpace();
        }

        [Fact]
        public async Task WechatWeb_Resolve_WhenLinked_ShouldReturnSession()
        {
            var openId = $"wx_openid_{ObjectId.GenerateNewId()}";
            string userId;
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var username = $"wx_user_{ObjectId.GenerateNewId()}";
                var user = await uow.Request(new CreateUserRequest
                {
                    Username = username,
                    Email = $"{username}@test.com",
                    Password = "Password123!".ToMd5(),
                    IsEnable = true,
                    RoleIds = [],
                    OrgCodes = [],
                });
                user.UpsertLogin(WechatLoginProviders.WechatWeb, openId, [new Claim("openid", openId)]);
                await uow.SaveChanges();
                userId = user.Id;
            }

            var code = FakeWechatApiClient.RegisterWeb(openId);
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var result = await uow.Request(new ResolveLoginRequest
                {
                    LoginProvider = WechatLoginProviders.WechatWeb,
                    Code = code,
                });
                result.IsLinked.ShouldBeTrue();
                result.Session!.UserId.ShouldBe(userId);
            }
        }

        [Fact]
        public async Task WechatWeb_LinkFlow_ShouldSmoke()
        {
            var openId = $"wx_openid_{ObjectId.GenerateNewId()}";
            var code = FakeWechatApiClient.RegisterWeb(openId);
            string UserLoginLinkToken;
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var resolve = await uow.Request(new ResolveLoginRequest
                {
                    LoginProvider = WechatLoginProviders.WechatWeb,
                    Code = code,
                });
                UserLoginLinkToken = resolve.UserLoginLinkToken!;
            }

            string userId;
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var username = $"wx_link_{ObjectId.GenerateNewId()}";
                var user = await uow.Request(new CreateUserRequest
                {
                    Username = username,
                    Email = $"{username}@test.com",
                    Password = "Password123!".ToMd5(),
                    IsEnable = true,
                    RoleIds = [],
                    OrgCodes = [],
                });
                await uow.SaveChanges();
                userId = user.Id;
                using var local = UserClient(userId);
                var (linked, _) = await local.PostGqlRequest(
                    "mutation($token: String!) { linkLogin(request: { userLoginLinkToken: $token }) { userId loginProvider } }",
                    new { token = UserLoginLinkToken });
                linked["errors"].ShouldBeNull();
                linked["data"]!["linkLogin"]!["userId"]!.GetValue<string>().ShouldBe(userId);
                linked["data"]!["linkLogin"]!["loginProvider"]!.GetValue<string>().ShouldBe(WechatLoginProviders.WechatWeb.Name);
            }

            var code2 = FakeWechatApiClient.RegisterWeb(openId);
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var result = await uow.Request(new ResolveLoginRequest
                {
                    LoginProvider = WechatLoginProviders.WechatWeb,
                    Code = code2,
                });
                result.IsLinked.ShouldBeTrue();
                result.Session!.UserId.ShouldBe(userId);
            }
        }
    }
}
