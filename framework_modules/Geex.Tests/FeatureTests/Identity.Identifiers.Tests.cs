using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.Accounting;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityIdentifierTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static string Code() => $"id_{ObjectId.GenerateNewId()}";
    private static string Phone() => $"138{Random.Shared.Next(10000000, 100000000)}";
    private static readonly string Password = "Initial-1!".ToMd5();

    [Theory]
    [InlineData(GeexConstants.SuperAdminId)]
    [InlineData(GeexConstants.SuperAdminName)]
    public async Task RenameCannotShadowAReservedLoginIdentifier(string username)
    {
        var tenant = Code();
        var original = Code();
        var id = await Create(username: original, tenant: tenant);
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var error = await Should.ThrowAsync<BusinessException>(() =>
            work.Request(new EditUserRequest { Id = id, Username = username }));
        error.Message.ShouldContain("保留");
        work.Query<IUser>().Single(x => x.Id == id).Username.ShouldBe(original);
        await CheckLogin(original, id, tenant);
    }

    [Theory]
    [InlineData("spaces")]
    [InlineData("reserved")]
    [InlineData("duplicate")]
    [InlineData("otherTenant")]
    [InlineData("unchanged")]
    public async Task EditUsernameKeepsTheAccountAddressable(string kind)
    {
        var before = Code();
        var id = await Create(before);
        var existing = Code();
        var owner = await Create(existing, tenant: kind == "otherTenant" ? Code() : null);
        var username = kind switch
        {
            "spaces" => $" {Code()} ",
            "reserved" => $" {GeexConstants.SuperAdminName} ",
            "unchanged" => before,
            _ => existing
        };
        var allowed = kind is "otherTenant" or "unchanged";
        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest(
            "mutation($request: EditUserRequest!) { editUser(request: $request) { id username } }",
            new { request = new { id, username } }, ignoreError: true);
        using var scope = RootService.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
        var actual = users.Single(x => x.Id == id).Username;
        var rejected = result["errors"] != null;
        await TestExtensions.WriteBusinessEvidence(nameof(EditUsernameKeepsTheAccountAddressable),
            new { kind, before, username, actual, rejected });
        actual.ShouldBe(allowed ? username : before);
        rejected.ShouldBe(!allowed);
        if (kind == "duplicate") await CheckLogin(existing, owner);
        await CheckLogin(actual, id);
    }

    private async Task<string> Create(string? username = null, string? phone = null, string? email = null,
        string? tenant = null, string? password = null)
    {
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = await uow.Request(new CreateUserRequest
        {
            Username = username ?? Code(), PhoneNumber = phone, Email = email, Password = password ?? Password
        });
        await uow.SaveChanges();
        return user.Id;
    }

    private async Task CheckLogin(string identifier, string? expected, string? tenant = null)
    {
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var byAuth = uow.Query<IAuthUser>().MatchUserIdentifier(identifier)?.Id;
        var byIdentity = uow.Query<IUser>().MatchUserIdentifier(identifier)?.Id;
        var request = new AuthenticateRequest { UserIdentifier = identifier, Password = Password };
        if (expected == null)
        {
            var error = await Should.ThrowAsync<BusinessException>(() => uow.Request(request));
            error.ExceptionCode.ShouldBe(GeexExceptionType.NotFound.Value);
        }
        else
        {
            var session = await uow.Request(request);
            await uow.SaveChanges();
            session.UserId.ShouldBe(expected);
        }
        byAuth.ShouldBe(expected);
        byIdentity.ShouldBe(expected);
    }

    [Fact]
    public async Task ExistingIdWinsOverIdenticalUsernameWithoutTryingTheOtherPassword()
    {
        var id = await Create();
        var otherPassword = "Other-1!".ToMd5();
        await Create(id, password: otherPassword);
        await CheckLogin(id, id);
        var error = await Should.ThrowAsync<BusinessException>(() =>
            ScopedService.GetRequiredService<IUnitOfWork>().Request(new AuthenticateRequest
            {
                UserIdentifier = id, Password = otherPassword
            }));
        error.ExceptionCode.ShouldBe(GeexExceptionType.NotFound.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExactUsernameWinsOverAnExistingContact(bool email)
    {
        var contact = email ? $"{Code()}@example.org" : Phone();
        var original = await Create(phone: email ? null : contact, email: email ? contact : null);
        await CheckLogin(contact, original);
        var byName = await Create(email ? contact : null);
        if (!email)
        {
            using var edit = RootService.CreateScope();
            var uow = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await uow.Request(new EditUserRequest { Id = byName, Username = contact });
            await uow.SaveChanges();
        }

        await CheckLogin(contact, byName);
        await CheckLogin(original, original);
        await TestExtensions.WriteBusinessEvidence(nameof(ExactUsernameWinsOverAnExistingContact), new { email, original, byName });
    }

    [Theory]
    [InlineData("phone")]
    [InlineData("email")]
    [InlineData("both")]
    public async Task AmbiguousContactCannotSelectAnArbitraryAccount(string match)
    {
        var value = match == "email" ? $"{Code()}@example.org" : Phone();
        var first = await Create(phone: match == "email" ? null : value, email: match == "email" ? value : null);
        var second = await Create();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var change = match == "phone" ? Builders<User>.Update.Set(x => x.PhoneNumber, value)
            : Builders<User>.Update.Set(x => x.Email, value);
        var stored = await work.DbContext.Collection<User>().UpdateOneAsync(x => x.Id == second, change);
        stored.ModifiedCount.ShouldBe(1);

        await CheckLogin(value, null);
        await CheckLogin(first, first);
        await CheckLogin(second, second);
        await TestExtensions.WriteBusinessEvidence(nameof(AmbiguousContactCannotSelectAnArbitraryAccount), new { match, first, second });
    }

    [Fact]
    public async Task HostLookupIncludesLegacyRowsAndExcludesOtherTenants()
    {
        var tenant = Code();
        var username = Code();
        var phone = Phone();
        var local = await Create(username, phone);
        var foreign = await Create(username, phone, tenant: tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var stored = await work.DbContext.Collection<User>().UpdateOneAsync(x => x.Id == local, Builders<User>.Update.Unset(x => x.TenantCode));
        stored.ModifiedCount.ShouldBe(1);

        await CheckLogin(foreign, null);
        await CheckLogin(local, null, tenant);
        await CheckLogin(username, local);
        await CheckLogin(phone, local);
        await CheckLogin(username, foreign, tenant);
        await CheckLogin(phone, foreign, tenant);
        await TestExtensions.WriteBusinessEvidence(nameof(HostLookupIncludesLegacyRowsAndExcludesOtherTenants), new { local, foreign });
    }

    [Theory]
    [InlineData("auth")]
    [InlineData("identity")]
    [InlineData("login")]
    [InlineData("wrongPassword")]
    public async Task SuperAdminExceptionRestoresFiltersWithinTheSameUnitOfWork(string operation)
    {
        var tenant = Code();
        var local = await Create(tenant: tenant);
        var foreign = await Create(tenant: Code());
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var filters = work.DbContext.DataFilters.ToArray();
        var ids = new[] { local, foreign, GeexConstants.SuperAdminId };
        string[] Visible() => work.Query<IUser>().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToArray();
        Visible().ShouldBe([local]);
        foreach (var identifier in new[] { GeexConstants.SuperAdminName, GeexConstants.SuperAdminId })
        {
            var request = new AuthenticateRequest { UserIdentifier = identifier, Password = GeexConstants.SuperAdminName.ToMd5() };
            if (operation == "auth")
                (work.Query<IAuthUser>().MatchUserIdentifier(identifier)?.Id).ShouldBe(GeexConstants.SuperAdminId);
            else if (operation == "identity")
                (work.Query<IUser>().MatchUserIdentifier(identifier)?.Id).ShouldBe(GeexConstants.SuperAdminId);
            else if (operation == "wrongPassword")
                await Should.ThrowAsync<BusinessException>(() => work.Request(request with { Password = Password }));
            else
            {
                var session = await work.Request(request);
                session.UserId.ShouldBe(GeexConstants.SuperAdminId);
                await work.SaveChanges();
            }

            var after = Visible();
            await TestExtensions.WriteBusinessEvidence(nameof(SuperAdminExceptionRestoresFiltersWithinTheSameUnitOfWork),
                new { operation, byId = identifier == GeexConstants.SuperAdminId, local, foreign, after });
            after.ShouldBe([local]);
            foreach (var filter in filters) Assert.Same(filter.Value, work.DbContext.DataFilters[filter.Key]);
        }
    }

    [Theory]
    [InlineData("create")]
    [InlineData("register")]
    [InlineData("external")]
    public async Task NewUsernameCannotUseAnotherAccountsPhone(string operation)
    {
        var phone = Phone();
        var existing = await Create(phone: phone);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var changed = await work.DbContext.Collection<User>().UpdateOneAsync(x => x.Id == existing,
            Builders<User>.Update.Unset(x => x.TenantCode));
        changed.ModifiedCount.ShouldBe(1);
        BusinessException error;
        if (operation == "register")
        {
            var own = Phone();
            var captcha = await work.Request(new SendCaptchaRequest
            {
                Purpose = CaptchaPurpose.Register, CaptchaProvider = CaptchaProvider.Sms, SmsCaptchaPhoneNumber = own
            });
            error = await Should.ThrowAsync<BusinessException>(() => work.Request(new RegisterUserRequest
            {
                Username = phone, PhoneNumber = own, Password = Password, CaptchaKey = captcha.Key, CaptchaCode = captcha.Code
            }));
        }
        else if (operation == "external")
        {
            var resolve = await work.Request(new ResolveLoginRequest
            {
                LoginProvider = TestLoginProviders.TestExternal, Code = TestLoginProvider.RegisterIdentity(Code())
            });
            error = await Should.ThrowAsync<BusinessException>(() => work.Request(new RegisterAndLinkLoginRequest
            {
                UserLoginLinkToken = resolve.UserLoginLinkToken!, Username = phone, Password = Password
            }));
        }
        else
        {
            error = await Should.ThrowAsync<BusinessException>(() =>
                work.Request(new CreateUserRequest { Username = phone, Password = Password }));
        }

        error.Message.ShouldContain("手机号");
        using var read = RootService.CreateScope();
        var users = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
        users.Any(x => x.Username == phone).ShouldBeFalse();
        users.Single(x => x.PhoneNumber == phone).Id.ShouldBe(existing);
    }

    [Theory]
    [InlineData("username", false)]
    [InlineData("username", true)]
    [InlineData("phone", false)]
    [InlineData("phone", true)]
    [InlineData("email", false)]
    [InlineData("email", true)]
    public async Task CreationChecksExistingFieldsWithinEachTenantInEitherOrder(string field, bool tenantFirst)
    {
        var tenant = Code();
        var value = field switch { "username" => Code(), "phone" => Phone(), _ => $"{Code()}@example.org" };
        Task<string> Add(string? code) => Create(username: field == "username" ? value : null,
            phone: field == "phone" ? value : null, email: field == "email" ? value : null, tenant: code);

        var first = await Add(tenantFirst ? tenant : null);
        var second = await Add(tenantFirst ? null : tenant);
        await Should.ThrowAsync<BusinessException>(() => Add(null));
        await Should.ThrowAsync<BusinessException>(() => Add(tenant));
        await TestExtensions.WriteBusinessEvidence(nameof(CreationChecksExistingFieldsWithinEachTenantInEitherOrder),
            new { field, tenantFirst, first, second });
    }

    [Fact]
    public async Task UsernameMayMatchAForeignPhoneAndANewPhoneMayMatchAnExistingName()
    {
        var phone = Phone();
        var tenant = Code();
        var foreign = await Create(phone: phone, tenant: tenant);
        var local = await Create(username: phone);
        var nameFirst = Phone();
        var matchByName = await Create(username: nameFirst);
        await Create(phone: nameFirst);
        await CheckLogin(nameFirst, matchByName);
        await CheckLogin(phone, local);
        await CheckLogin(phone, foreign, tenant);
    }
}
