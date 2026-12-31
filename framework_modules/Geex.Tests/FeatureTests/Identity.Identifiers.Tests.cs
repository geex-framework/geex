using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Authorization;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.Accounting;
using Geex.MultiTenant;
using Geex.Storage;
using HotChocolate;
using HotChocolate.Execution;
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentContactCreationCommitsOnlyOneOwner(bool phone)
    {
        var value = phone ? Phone() : $"{Code()}@example.org";
        using var a = RootService.CreateScope();
        using var b = RootService.CreateScope();
        var winner = a.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var other = b.ServiceProvider.GetRequiredService<IUnitOfWork>();
        CreateUserRequest Request() => new()
        {
            Username = Code(), Password = Password, Email = phone ? null : value, PhoneNumber = phone ? value : null
        };
        var first = winner.Create(Request());
        var second = other.Create(Request());
        await winner.SaveChanges();
        var conflict = await Should.ThrowAsync<MongoWriteException>(() => other.SaveChanges());
        conflict.WriteError.Category.ShouldBe(ServerErrorCategory.DuplicateKey);
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        var error = handler.Handle(handler.CreateUnexpectedError(conflict).Build());
        error.Code.ShouldBe(GeexExceptionType.Conflict.Value);
        error.Message.ShouldContain(phone ? "手机号" : "邮箱");
        error.Extensions!["reason"].ShouldBe("DuplicateValue");
        error.Extensions["field"].ShouldBe(phone ? "phoneNumber" : "email");
        using var read = RootService.CreateScope();
        var users = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>();
        users.Single(u => u.Id == first.Id || u.Id == second.Id).Id.ShouldBe(first.Id);
    }

    [Theory]
    [InlineData("sameUsername")]
    [InlineData("existingPhone")]
    [InlineData("existingUsername")]
    public async Task ConcurrentAccountCreationChecksCommittedLoginNames(string order)
    {
        var identifier = Phone();
        var firstName = order == "existingPhone" ? Code() : identifier;
        var secondName = order == "existingUsername" ? Code() : identifier;
        using var a = RootService.CreateScope();
        using var b = RootService.CreateScope();
        var winner = a.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var other = b.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var first = winner.Create(new CreateUserRequest
        {
            Username = firstName, PhoneNumber = order == "existingPhone" ? identifier : null, Password = Password
        });
        var second = other.Create(new CreateUserRequest
        {
            Username = secondName, PhoneNumber = order == "existingUsername" ? identifier : null, Password = Password
        });
        other.PreSaveChanges += () => winner.SaveChanges();
        if (order == "existingUsername") await other.SaveChanges();
        else if (order == "existingPhone")
        {
            var failure = await Should.ThrowAsync<BusinessException>(() => other.SaveChanges());
            failure.ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
        }
        else
        {
            var conflict = await Should.ThrowAsync<MongoWriteException>(() => other.SaveChanges());
            conflict.WriteError.Category.ShouldBe(ServerErrorCategory.DuplicateKey);
        }

        using var read = RootService.CreateScope();
        var users = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>();
        users.Single(u => u.Id == first.Id).Username.ShouldBe(firstName);
        users.Any(u => u.Id == second.Id).ShouldBe(order == "existingUsername");
    }

    [Fact]
    public async Task SavingAnExistingUserDoesNotRecheckALaterPhoneAssignment()
    {
        var phone = Phone();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var named = work.Create(new CreateUserRequest { Username = phone, Password = Password });
        await work.SaveChanges();
        var contact = await Create(phone: phone);
        named.Nickname = Code();
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var users = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
        users.Single(x => x.Id == named.Id).Nickname.ShouldBe(named.Nickname);
        users.Single(x => x.PhoneNumber == phone).Id.ShouldBe(contact);
    }

    [Fact]
    public async Task UsernameIsCreateOnlyAndUnknownEditInputDoesNotChangeTheAccount()
    {
        var original = Code();
        var id = await Create(original);
        using var client = SuperAdminClient;
        const string edit = "mutation($request: EditUserRequest!) { editUser(request: $request) { id username } }";
        var (schema, _) = await client.PostGqlRequest("""
            query { __type(name: "EditUserRequest") { inputFields { name } } }
            """);
        var fields = schema["data"]!["__type"]!["inputFields"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToArray();
        fields.ShouldContain("nickname");
        fields.ShouldNotContain("username");
        var revision = await client.ReadIdentityRevision("users", id);

        await client.PostGqlRequest(edit, new { request = new { id, revision, username = Code() } }, ignoreError: true);
        using (var check = RootService.CreateScope())
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Single(x => x.Id == id).Username.ShouldBe(original);
        var (saved, _) = await client.PostGqlRequest(edit, new { request = new { id, revision, nickname = "只改昵称" } });
        saved["data"]!["editUser"]!["username"]!.ToString().ShouldBe(original);
        using var read = RootService.CreateScope();
        var user = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Single(x => x.Id == id);
        user.Username.ShouldBe(original);
        user.Nickname.ShouldBe("只改昵称");
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<UserChangeRecord>()
            .Where(x => x.UserId == id).ToList()
            .ShouldContain(x => x.Source == "编辑用户" && x.Changes.Any(change => change.Key == "nickname"));
        using var query = new global::MongoDB.Entities.DbContext(read.ServiceProvider, entityTrackingEnabled: false);
        var users = query.Query<IUser>().Where(x => x.Username == original);
        users.Select(x => new { x.Id, x.Username }).ToList().Single().Username.ShouldBe(original);
        Should.Throw<NotSupportedException>(() => users.Select(x => new { x.Id, x.RoleNames }).ToList());
        await CheckLogin(original, id);
    }

    [Fact]
    public async Task DirectUserEditPersistsOneHistoryEntryForTheChangedField()
    {
        var id = await Create();
        using (var edit = RootService.CreateScope())
        {
            var work = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = work.Query<IUser>().Single(x => x.Id == id);
            await user.EditAsync(new EditUserRequest { Id = id, Revision = user.Revision, Nickname = "实体编辑" });
            await work.SaveChanges();
        }

        using var read = RootService.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        db.Query<IUser>().Single(x => x.Id == id).Nickname.ShouldBe("实体编辑");
        var entry = db.Query<UserChangeRecord>().Single(x => x.UserId == id && x.Source == "编辑用户");
        entry.Changes.ShouldHaveSingleItem().Key.ShouldBe("nickname");
    }

    [Fact]
    public async Task DirectUserEditRequiresTheUnitOfWorkUsedByScopedIdentityServices()
    {
        var id = await Create();
        using var scope = RootService.CreateScope();
        using var other = new GeexDbContext(scope.ServiceProvider);
        var user = other.Query<IUser>().Single(x => x.Id == id);
        var failure = await AttemptInvalidEditAndCheckSavedState(other, user, id, user.Revision);
        Assert.IsType<InvalidOperationException>(failure);
    }

    [Fact]
    public async Task DirectUserEditRejectsAnUntrackedCopyEvenWhenTheSameIdIsTracked()
    {
        var id = await Create();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = work.Query<IUser>().Single(x => x.Id == id);
        var copy = work.Query<IUser>().AsNoTracking().Single(x => x.Id == id);
        Assert.NotSame(tracked, copy);

        var failure = await AttemptInvalidEditAndCheckSavedState(work, copy, id, tracked.Revision);
        Assert.IsType<InvalidOperationException>(failure);
    }

    [Fact]
    public async Task DirectUserEditRejectsAnotherLegacyUserWithTheSameRevision()
    {
        var id = await Create();
        var reviewedId = await Create();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.DbContext.Collection<User>().UpdateManyAsync(x => x.Id == id || x.Id == reviewedId,
            Builders<User>.Update.Unset(x => x.Revision));
        var target = work.Query<IUser>().Single(x => x.Id == id);
        var reviewed = work.Query<IUser>().Single(x => x.Id == reviewedId);
        target.Revision.ShouldBe("");
        reviewed.Revision.ShouldBe(target.Revision);

        var failure = await AttemptInvalidEditAndCheckSavedState(work, target, reviewed.Id, reviewed.Revision);
        Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.SelectionChanged);
    }

    private async Task<Exception?> AttemptInvalidEditAndCheckSavedState(IUnitOfWork work, IUser target,
        string reviewedId, string revision)
    {
        var nickname = target.Nickname;
        var role = work.Attach(new Role(Code()));
        await work.SaveChanges();
        var roleRevision = role.Revision;
        var failure = await Record.ExceptionAsync(() => target.EditAsync(new EditUserRequest
        {
            Id = reviewedId, Revision = revision, Nickname = "不应保存", RoleIds = new List<string> { role.Id }
        }));
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = db.Query<IUser>().Single(x => x.Id == target.Id);
        saved.Nickname.ShouldBe(nickname);
        saved.Revision.ShouldBe(revision);
        saved.RoleIds.ShouldBeEmpty();
        db.GetEnforcer().GetRolesForUser(saved.Id).ShouldBeEmpty();
        db.Query<IRole>().Single(x => x.Id == role.Id).Revision.ShouldBe(roleRevision);
        db.Query<UserChangeRecord>().Any(x => x.UserId == saved.Id).ShouldBeFalse();
        target.Nickname.ShouldBe(nickname);
        target.RoleIds.ShouldBeEmpty();
        return failure;
    }

    [Fact]
    public async Task AdminSuppliedClaimsSurviveCreationAndPartialEdit()
    {
        string id, revision;
        using (var create = RootService.CreateScope())
        {
            var uow = create.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = uow.Create(new CreateUserRequest
            {
                Username = Code(), Password = Password, Claims = [new UserClaim("department", "operations")]
            });
            id = user.Id;
            await uow.SaveChanges();
            revision = user.Revision;
        }
        using (var edit = RootService.CreateScope())
        {
            var uow = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await uow.Request(new EditUserRequest { Id = id, Revision = revision, Nickname = "新昵称" });
            await uow.SaveChanges();
        }
        using var read = RootService.CreateScope();
        var readUow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var row = readUow.Query<User>().Single(x => x.Id == id);
        row.Claims.ShouldHaveSingleItem().ClaimType.ShouldBe("department");
        row.Claims.Single().ClaimValue.ShouldBe("operations");
        row.Nickname.ShouldBe("新昵称");
        readUow.Query<UserChangeRecord>().Where(x => x.UserId == id).ToList()
            .ShouldContain(x => x.Source == "编辑用户" && x.Changes.Any(change => change.Key == "nickname"));
    }

    private async Task<string> Create(string? username = null, string? phone = null, string? email = null,
        string? tenant = null, string? password = null)
    {
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = uow.Create(new CreateUserRequest
        {
            Username = username ?? Code(), PhoneNumber = phone, Email = email, Password = password ?? Password
        });
        await uow.SaveChanges();
        return user.Id;
    }

    [Theory]
    [InlineData("username", true)]
    [InlineData("phoneNumber", true)]
    [InlineData("email", true)]
    [InlineData("username", false)]
    [InlineData("phoneNumber", false)]
    [InlineData("email", false)]
    public async Task DuplicateCreationIdentifiesTheFieldWithOrWithoutAssignments(string field, bool assigned)
    {
        var value = field switch { "username" => Code(), "phoneNumber" => Phone(), _ => Code() + "@example.org" };
        await Create(field == "username" ? value : null, field == "phoneNumber" ? value : null, field == "email" ? value : null);
        var request = new Dictionary<string, object> { ["username"] = Code(), ["password"] = Password, [field] = value };
        if (assigned)
        {
            var work = ScopedService.GetRequiredService<IUnitOfWork>();
            var org = work.Attach(new Org(Code(), "Team"));
            await work.SaveChanges();
            request["organizations"] = new[] { new { id = org.Id, code = org.Code } };
        }
        using var client = SuperAdminClient;
        const string mutation = "mutation($request: CreateUserRequest!) { createUser(request: $request) { id } }";
        var (failure, _) = await client.PostGqlRequest(mutation, new { request }, ignoreError: true);
        var extensions = failure["errors"]![0]!["extensions"]!;
        ((string?)extensions["code"]).ShouldBe("Conflict");
        ((string?)extensions["reason"]).ShouldBe("DuplicateValue");
        ((string?)extensions["field"]).ShouldBe(field);
        request[field] = field switch { "username" => Code(), "phoneNumber" => Phone(), _ => Code() + "@example.org" };
        var (success, _) = await client.PostGqlRequest(mutation, new { request });
        var name = (string)request["username"];
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(u => u.Username == name);
        saved.Id.ShouldBe((string?)success["data"]!["createUser"]!["id"]);
        saved.OrgCodes.Count.ShouldBe(assigned ? 1 : 0);
    }

    [Theory]
    [InlineData("email", true)]
    [InlineData("phoneNumber", true)]
    [InlineData("email", false)]
    [InlineData("phoneNumber", false)]
    public async Task ContactEditsRejectDuplicatesAndMalformedValues(string field, bool duplicate)
    {
        var phone = Phone();
        var email = Code() + "@example.org";
        await Create(phone: phone, email: email);
        var id = await Create();
        using var client = SuperAdminClient;
        var attempted = duplicate ? (field == "email" ? email : phone) : "invalid";
        var request = new Dictionary<string, string> { ["id"] = id, ["revision"] = await client.ReadIdentityRevision("users", id), [field] = attempted };
        var (response, _) = await client.PostGqlRequest(
            "mutation($request: EditUserRequest!) { editUser(request: $request) { id } }", new { request }, ignoreError: true);
        response["errors"].ShouldNotBeNull();
        if (duplicate)
        {
            var extensions = response["errors"]![0]!["extensions"]!;
            ((string?)extensions["reason"]).ShouldBe("DuplicateValue");
            ((string?)extensions["field"]).ShouldBe(field);
        }
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == id);
        saved.Email.ShouldBeNull();
        saved.PhoneNumber.ShouldBeNull();
    }

    [Fact]
    public async Task ContactEditsAllowAnotherTenantAndDistinguishOmissionFromClearing()
    {
        var phone = Phone();
        var email = Code() + "@example.org";
        var other = await Create(phone: phone, email: email, tenant: Code());
        var id = await Create();
        using var client = SuperAdminClient;
        const string edit = "mutation($request: EditUserRequest!) { editUser(request: $request) { id } }";
        await client.PostGqlRequest(edit, new { request = new { id, revision = await client.ReadIdentityRevision("users", id), email, phoneNumber = phone } });
        await client.PostGqlRequest(edit, new { request = new { id, revision = await client.ReadIdentityRevision("users", id), email, phoneNumber = phone, nickname = "同值" } });
        await client.PostGqlRequest(edit, new { request = new { id, revision = await client.ReadIdentityRevision("users", id), phoneNumber = (string?)null } });
        using (var read = RootService.CreateScope())
        {
            var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == id);
            saved.Email.ShouldBe(email);
            saved.PhoneNumber.ShouldBeNull();
            saved.Nickname.ShouldBe("同值");
        }
        await client.PostGqlRequest(edit, new { request = new { id, revision = await client.ReadIdentityRevision("users", id), email = (string?)null } });
        using var check = RootService.CreateScope();
        var work = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<User>().Single(x => x.Id == id).Email.ShouldBeNull();
        using var all = work.DbContext.DisableAllDataFilters();
        var foreign = work.Query<User>().Single(x => x.Id == other);
        foreign.PhoneNumber.ShouldBe(phone);
        foreign.Email.ShouldBe(email);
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
            // 存量同名手机号由旧数据产生, 当前创建和编辑契约不能再构造该状态.
            var legacy = await uow.DbContext.Collection<User>().UpdateOneAsync(x => x.Id == byName,
                Builders<User>.Update.Set(x => x.Username, contact));
            legacy.ModifiedCount.ShouldBe(1);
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
        // 模拟升级检查前仍缺失宿主租户键的历史记录.
        var stored = await work.DbContext.Collection<User>().UpdateOneAsync(x => x.Id == second, change.Unset(x => x.TenantCode));
        stored.ModifiedCount.ShouldBe(1);

        await CheckLogin(value, null);
        await CheckLogin(first, first);
        await CheckLogin(second, second);
        await TestExtensions.WriteBusinessEvidence(nameof(AmbiguousContactCannotSelectAnArbitraryAccount), new { match, first, second });
    }

    [Fact]
    public async Task SwitchedSessionResolvesItsOwnIdentityAndOnlyLocalBusinessUsers()
    {
        var tenant = Code();
        var local = await Create(tenant: tenant);
        using var admin = SuperAdminClient;
        admin.DefaultRequestHeaders.Add("__tenant", tenant);
        var (response, _) = await admin.PostGqlRequest("""
            query SwitchedIdentity {
              currentUser { id username }
              users { totalCount items { id } }
              usersCache { id }
            }
            """);
        var data = response["data"]!;
        ((string?)data["currentUser"]?["id"]).ShouldBe(GeexConstants.SuperAdminId);
        ((int)data["users"]!["totalCount"]!).ShouldBe(1);
        ((string?)data["users"]!["items"]![0]!["id"]).ShouldBe(local);
        data["usersCache"]!.AsArray().Select(row => (string?)row!["id"]).ShouldBe([local]);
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
    public async Task OnlyAuthenticationCanResolveTheReservedLoginOutsideTheHost(string operation)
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
                work.Query<IAuthUser>().MatchUserIdentifier(identifier).ShouldBeNull();
            else if (operation == "identity")
                work.Query<IUser>().MatchUserIdentifier(identifier).ShouldBeNull();
            else if (operation == "wrongPassword")
                await Should.ThrowAsync<BusinessException>(() => work.Request(request with { Password = Password }));
            else
            {
                var session = await work.Request(request);
                session.UserId.ShouldBe(GeexConstants.SuperAdminId);
                await work.SaveChanges();
            }

            var after = Visible();
            await TestExtensions.WriteBusinessEvidence(nameof(OnlyAuthenticationCanResolveTheReservedLoginOutsideTheHost),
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
            error = Should.Throw<BusinessException>(() =>
                work.Create(new CreateUserRequest { Username = phone, Password = Password }));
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
