using System.Security.Claims;
using Geex.Abstractions;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class IdentityUserLoginServiceTests : TestsBase
    {
        public IdentityUserLoginServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task SameLogin_CanBindAcrossTenants()
        {
            var provider = LoginProviderEnum.FromValue($"TestWechat_{ObjectId.GenerateNewId()}");
            var openId = $"openid_{ObjectId.GenerateNewId()}";
            var tenantA = $"tenant_a_{ObjectId.GenerateNewId()}";
            var tenantB = $"tenant_b_{ObjectId.GenerateNewId()}";
            string? userIdA = null;
            string? userIdB = null;

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await uow.Request(new CreateTenantRequest { Code = tenantA, Name = "Tenant A" });
                await uow.Request(new CreateTenantRequest { Code = tenantB, Name = "Tenant B" });
                await uow.SaveChanges();
            }

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
                using (currentTenant.Change(tenantA))
                {
                    var username = $"user_a_{ObjectId.GenerateNewId()}";
                    var user = await uow.Request(new CreateUserRequest
                    {
                        Username = username,
                        Email = $"{username}@test.com",
                        Password = "Password123!".ToMd5(),
                        Nickname = "User A",
                        IsEnable = true,
                        RoleIds = [],
                        OrgCodes = []
                    });
                    user.UpsertLogin(provider, openId, [new Claim("nickname", "wx-a")]);
                    await uow.SaveChanges();
                    userIdA = user.Id;
                    user.TenantCode.ShouldBe(tenantA);
                    user.Logins.First().TenantCode.ShouldBe(tenantA);
                }
            }

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
                using (currentTenant.Change(tenantB))
                {
                    var username = $"user_b_{ObjectId.GenerateNewId()}";
                    var user = await uow.Request(new CreateUserRequest
                    {
                        Username = username,
                        Email = $"{username}@test.com",
                        Password = "Password123!".ToMd5(),
                        Nickname = "User B",
                        IsEnable = true,
                        RoleIds = [],
                        OrgCodes = []
                    });
                    user.UpsertLogin(provider, openId, [new Claim("nickname", "wx-b")]);
                    await uow.SaveChanges();
                    userIdB = user.Id;
                    user.TenantCode.ShouldBe(tenantB);
                    user.Logins.First().TenantCode.ShouldBe(tenantB);
                }
            }

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
                using (currentTenant.Change(tenantA))
                {
                    var found = uow.Query<User>().FindByLogin(provider, openId);
                    found.ShouldNotBeNull();
                    found.Id.ShouldBe(userIdA);
                }

                using (currentTenant.Change(tenantB))
                {
                    var found = uow.Query<User>().FindByLogin(provider, openId);
                    found.ShouldNotBeNull();
                    found.Id.ShouldBe(userIdB);
                }
            }

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await uow.DbContext.Query<Tenant>().Where(x => x.Code == tenantA || x.Code == tenantB).DeleteAsync();
            }
        }

        [Fact]
        public async Task SameLogin_CannotBindToDifferentUserInSameTenant()
        {
            var provider = LoginProviderEnum.FromValue($"TestWechat_{ObjectId.GenerateNewId()}");
            var openId = $"openid_{ObjectId.GenerateNewId()}";
            var tenantCode = $"tenant_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await uow.Request(new CreateTenantRequest { Code = tenantCode, Name = "Tenant" });
                await uow.SaveChanges();
            }

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
                using (currentTenant.Change(tenantCode))
                {
                    var username1 = $"user1_{ObjectId.GenerateNewId()}";
                    var user1 = await uow.Request(new CreateUserRequest
                    {
                        Username = username1,
                        Email = $"{username1}@test.com",
                        Password = "Password123!".ToMd5(),
                        Nickname = "User 1",
                        IsEnable = true,
                        RoleIds = [],
                        OrgCodes = []
                    });
                    user1.UpsertLogin(provider, openId);
                    await uow.SaveChanges();

                    var username2 = $"user2_{ObjectId.GenerateNewId()}";
                    var user2 = await uow.Request(new CreateUserRequest
                    {
                        Username = username2,
                        Email = $"{username2}@test.com",
                        Password = "Password123!".ToMd5(),
                        Nickname = "User 2",
                        IsEnable = true,
                        RoleIds = [],
                        OrgCodes = []
                    });

                    Should.Throw<BusinessException>(() => user2.UpsertLogin(provider, openId));
                }
            }

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await uow.DbContext.Query<Tenant>().Where(x => x.Code == tenantCode).DeleteAsync();
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TenantLoginBindingUsesTheOuterTransactionAndRetainsVisibility(bool commit)
        {
            var tenant = "tenant_" + ObjectId.GenerateNewId();
            var password = "Initial-1!".ToMd5();
            string userId;
            using (var setup = RootService.CreateScope())
            {
                var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await work.Request(new CreateTenantRequest { Code = tenant, Name = tenant });
                await work.SaveChanges();
                using var context = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
                var user = await work.Request(new CreateUserRequest
                {
                    Username = "local_" + ObjectId.GenerateNewId(), Password = password
                });
                await work.SaveChanges();
                userId = user.Id;
            }

            using (var foreign = RootService.CreateScope())
            {
                using var context = foreign.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("other_" + tenant);
                var work = foreign.ServiceProvider.GetRequiredService<IUnitOfWork>();
                work.Query<IUser>().InTenant(tenant).Any(x => x.Id == userId).ShouldBeFalse();
                (await work.Request(new EnsureLocalLoginRequest { UserId = userId })).ShouldBeFalse();
            }

            using var login = RootService.CreateScope();
            using var current = login.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var uow = login.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var bindings = uow.DbContext.Collection<UserLogin>();
            _ = uow.StartExplicitTransaction();
            var session = await uow.Request(new AuthenticateRequest { UserIdentifier = userId, Password = password });
            await uow.SaveChanges();
            var pending = await bindings.Find(uow.DbContext.Session, x => x.UserId == userId).SingleAsync();
            var before = await bindings.CountDocumentsAsync(x => x.UserId == userId);
            if (commit) await uow.CommitExplicitTransaction();
            else await uow.DbContext.AbortTransactionAsync();
            var after = await bindings.CountDocumentsAsync(x => x.UserId == userId);
            await TestExtensions.WriteBusinessEvidence(nameof(TenantLoginBindingUsesTheOuterTransactionAndRetainsVisibility),
                new { userId, tenant, commit, pending.Id, pending.TenantCode, before, after });
            session.UserId.ShouldBe(userId);
            pending.TenantCode.ShouldBe(tenant);
            pending.LoginProvider.ShouldBe(LoginProviderEnum.Local);
            pending.LoginProviderId.ShouldBe(userId);
            before.ShouldBe(0);
            after.ShouldBe(commit ? 1 : 0);
            using var read = RootService.CreateScope();
            var reader = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            UserLogin.Find(reader, LoginProviderEnum.Local, userId).ShouldBeNull();
            using var tenantScope = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            (UserLogin.Find(reader, LoginProviderEnum.Local, userId)?.Id).ShouldBe(commit ? pending.Id : null);
        }

        [Fact]
        public async Task PasswordLoginReusesLegacyHostBinding()
        {
            var password = "Initial-1!".ToMd5();
            string userId, loginId;
            using (var setup = RootService.CreateScope())
            {
                var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var account = await work.Request(new CreateUserRequest
                {
                    Username = "local_" + ObjectId.GenerateNewId(), Password = password
                });
                userId = account.Id;
                loginId = account.UpsertLogin(LoginProviderEnum.Local, userId).Id;
                await work.SaveChanges();
                var result = await work.DbContext.Collection<UserLogin>()
                    .UpdateOneAsync(x => x.Id == loginId, Builders<UserLogin>.Update.Unset(x => x.TenantCode));
                result.ModifiedCount.ShouldBe(1);
            }

            using (var login = RootService.CreateScope())
            {
                var work = login.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var session = await work.Request(new AuthenticateRequest { UserIdentifier = userId, Password = password });
                await work.SaveChanges();
                session.UserId.ShouldBe(userId);
            }

            using var read = RootService.CreateScope();
            var ids = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<UserLogin>()
                .Where(x => x.UserId == userId && x.LoginProvider == LoginProviderEnum.Local).Select(x => x.Id).ToList();
            await TestExtensions.WriteBusinessEvidence(nameof(PasswordLoginReusesLegacyHostBinding), new { userId, loginId, ids });
            ids.ShouldBe([loginId]);
        }
    }
}
