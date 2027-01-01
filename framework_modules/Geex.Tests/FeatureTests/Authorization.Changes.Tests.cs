using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Gql;
using Geex.Extensions.Identity.Migrations;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;
using StackExchange.Redis.Extensions.Core.Abstractions;
using RedisChannel = StackExchange.Redis.RedisChannel;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public partial class AuthorizationChangesTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly AppPermission QueryUsers = IdentityPermission.UserPermission.Query;
    private static readonly AppPermission QueryRoles = IdentityPermission.RolePermission.Query;

    private const string CopyMutation = "mutation($request: CopyRoleRequest!) { copyRole(request: $request) { id code name } }";
    private const string CopyPreview = """
        query($source: RevisionTargetInput!, $toRoleCode: String!) {
          roleCopyPreview(source: $source, toRoleCode: $toRoleCode) {
            targetId targetName
            permissions { before added removed memberCount permissionRevision affectedUsers { id username added removed } }
          }
        }
        """;

    private static async Task<JsonObject> ReadRoleTarget(HttpClient client, string id) =>
        new() { ["id"] = id, ["revision"] = await client.ReadIdentityRevision("roles", id) };

    private static CopyRoleRequest ReviewedCopy(IUnitOfWork work, string sourceId, string targetId, string code) => new()
    {
        Source = new(sourceId, work.Query<Role>().Single(role => role.Id == sourceId).Revision),
        ToRoleCode = code,
        TargetPermissionRevision = work.GetEnforcer().ReadRoleGrants(targetId).Revision
    };

    private static async Task<RoleCopyReview> ReadCopyPreview(HttpClient client, JsonObject source, string toRoleCode)
    {
        var (data, _) = await client.PostGqlRequest(CopyPreview, new { source, toRoleCode });
        return data["data"]!["roleCopyPreview"].Deserialize<RoleCopyReview>(JsonSerializerOptions.Web).ShouldNotBeNull();
    }

    [Fact]
    public async Task CopyRoleRejectsChangedSourceAlreadyTrackedBeforeCopy()
    {
        var (sourceId, _, _) = await CreateMember();
        var (targetId, _, code) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var admin = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var request = ReviewedCopy(work, sourceId, targetId, code);
        await Authorize(sourceId, "Role", QueryRoles);

        var failure = await Record.ExceptionAsync(() => work.Request(request));
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.GetEnforcer().ReadRoleGrants(targetId).Revision.ShouldBe(request.TargetPermissionRevision);
        Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.RevisionChanged);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("target")]
    [InlineData("created")]
    [InlineData("deleted")]
    public async Task CopyRoleRequiresCurrentSourceAndReviewedDestination(string changed)
    {
        var (sourceId, _, _) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        using var admin = SuperAdminClient;
        var source = await ReadRoleTarget(admin, sourceId);
        var code = "copy_" + ObjectId.GenerateNewId();
        async Task<string> CreateTarget()
        {
            using var setup = RootService.CreateScope();
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Create(new CreateRoleRequest { RoleCode = code, RoleName = "Existing", AllowedPermissions = new List<AppPermission> { QueryRoles } });
            await work.SaveChanges();
            return role.Id;
        }

        var targetId = changed == "created" ? null : await CreateTarget();
        var preview = await ReadCopyPreview(admin, source, code);
        preview.TargetId.ShouldBe(targetId);
        preview.TargetName.ShouldBe(targetId == null ? null : "Existing");
        preview.Permissions.Added.ShouldBe([QueryUsers.Value]);
        if (targetId == null) preview.Permissions.PermissionRevision.ShouldBeNull();
        else
        {
            preview.Permissions.Removed.ShouldBe([QueryRoles.Value]);
            preview.Permissions.PermissionRevision.ShouldNotBeNullOrEmpty();
        }

        if (changed == "created") targetId = await CreateTarget();
        if (changed == "source") await Authorize(sourceId, "Role", IdentityPermission.RolePermission.Create);
        if (changed == "target") await Authorize(targetId!, "Role", IdentityPermission.RolePermission.Create);
        if (changed == "deleted")
        {
            await admin.PostGqlRequest("mutation($targets: [RevisionTargetInput!]!) { deleteRole(targets: $targets) }",
                new { targets = new[] { await ReadRoleTarget(admin, targetId!) } });
        }
        var request = new { source, toRoleCode = code, targetPermissionRevision = preview.Permissions.PermissionRevision };
        using var result = await admin.PostAsJsonAsync(GqlEndpoint, new { query = CopyMutation, variables = new { request } });
        result.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var read = RootService.CreateScope();
        var stored = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().SingleOrDefault(x => x.Code == code);
        if (changed == "deleted") stored.ShouldBeNull();
        else
        {
            stored.ShouldNotBeNull().Id.ShouldBe(targetId);
            stored.Permissions.ShouldBe([changed == "target" ? IdentityPermission.RolePermission.Create.Value : QueryRoles.Value]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyRoleRejectsUnreviewedOverwriteAndSelfCopy(bool self)
    {
        var (source, _, sourceCode) = await CreateMember();
        var (other, _, otherCode) = await CreateMember();
        await Authorize(source, "Role", QueryUsers);
        await Authorize(other, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        var id = self ? source : other;
        var original = await admin.ReadIdentityRevision("roles", id);
        var request = new { source = await ReadRoleTarget(admin, source), toRoleCode = self ? sourceCode : otherCode };
        using var response = await admin.PostAsJsonAsync(GqlEndpoint, new { query = CopyMutation, variables = new { request } });

        using var read = RootService.CreateScope();
        var persisted = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Single(r => r.Id == id);
        persisted.Permissions.ShouldBe([self ? QueryUsers.Value : QueryRoles.Value]);
        persisted.Revision.ShouldBe(original);
        response.StatusCode.ShouldBe(self ? HttpStatusCode.BadRequest : HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task UserGrantCannotOverwriteAnInterveningGrant()
    {
        var (_, userId, _) = await CreateMember();
        using var client = SuperAdminClient;
        var (original, _) = await client.PostGqlRequest(Details, new { userId });
        var reviewed = original["data"]!["userPermissionDetails"]!["permissionRevision"]!.GetValue<string>();
        ReadDetails(original).Any(item => item.Direct).ShouldBeFalse();
        await Authorize(userId, "User", QueryUsers);
        var latest = await client.ReadIdentityRevision("users", userId);

        const string query = "mutation($request: AuthorizeRequest!) { authorize(request: $request) }";
        Task<HttpResponseMessage> Replace(string? revision)
        {
            var request = JsonSerializer.SerializeToNode(new
            {
                target = userId, authorizeTargetType = "User", allowedPermissions = new[] { QueryRoles.Value }
            })!;
            if (revision != null) request["permissionRevision"] = revision;
            return client.PostAsJsonAsync(GqlEndpoint, new { query, variables = new { request } });
        }

        using var stale = await Replace(reviewed);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ErrorCode((await stale.Content.ReadFromJsonAsync<JsonNode>())!).ShouldBe("Conflict");
        using var missing = await Replace("stale-revision-basis");
        missing.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        var (details, _) = await client.PostGqlRequest(Details, new { userId });
        ReadDetails(details).Where(item => item.Direct).Select(item => item.Permission).ShouldBe([QueryUsers.Value]);
        (await client.ReadIdentityRevision("users", userId)).ShouldBe(latest);

        var refreshed = details["data"]!["userPermissionDetails"]!["permissionRevision"]!.GetValue<string>();
        refreshed.ShouldNotBe(reviewed);
        using var retry = await Replace(refreshed);
        retry.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (saved, _) = await client.PostGqlRequest(Details, new { userId });
        ReadDetails(saved).Where(item => item.Direct).Select(item => item.Permission).ShouldBe([QueryRoles.Value]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RolePreviewCannotOverwriteAnInterveningGrant(bool rename)
    {
        var (id, _, _) = await CreateMember();
        using var client = SuperAdminClient;
        var third = IdentityPermission.RolePermission.Create;
        await Authorize(id, "Role", QueryUsers);
        var original = new[] { QueryUsers.Value, QueryRoles.Value };
        var (preview, _) = await client.PostGqlRequest(Preview, new { roleId = id, allowedPermissions = original });
        var revision = (string?)preview["data"]!["rolePermissionPreview"]!["permissionRevision"];
        var roleRevision = await client.ReadIdentityRevision("roles", id);
        var latest = new[] { QueryUsers.Value, third.Value };
        var winner = "winner_" + ObjectId.GenerateNewId();
        const string update = "mutation($request: UpdateRoleRequest!) { updateRole(request: $request) { id } }";
        await client.PostGqlRequest(update, new { request = new { id, revision = roleRevision, name = winner, permissionRevision = revision, allowedPermissions = latest } });

        async Task<HttpStatusCode> Confirm(string? basis, string[] permissions)
        {
            var request = rename
                ? JsonSerializer.SerializeToNode(new { id, revision = roleRevision, name = "Reviewed", allowedPermissions = permissions })
                : JsonSerializer.SerializeToNode(new { target = id, authorizeTargetType = "Role", allowedPermissions = permissions });
            if (basis != null) request!["permissionRevision"] = basis;
            var query = rename ? update : "mutation($request: AuthorizeRequest!) { authorize(request: $request) }";
            using var response = await client.PostAsJsonAsync(GqlEndpoint, new { query, variables = new { request } });
            return response.StatusCode;
        }

        void Verify(string name, string[] permissions)
        {
            using var scope = RootService.CreateScope();
            var role = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Single(x => x.Id == id);
            role.Name.ShouldBe(name);
            role.Permissions.Order().ShouldBe(permissions.Order());
        }

        revision.ShouldNotBeNullOrEmpty();
        (await Confirm("stale-revision-basis", original)).ShouldNotBe(HttpStatusCode.OK);
        (await Confirm(revision, original)).ShouldBe(HttpStatusCode.Conflict);
        Verify(winner, latest);
        roleRevision = await client.ReadIdentityRevision("roles", id);
        var reviewed = latest.Append(QueryRoles.Value).ToArray();
        var (fresh, _) = await client.PostGqlRequest(Preview, new { roleId = id, allowedPermissions = reviewed });
        (await Confirm((string?)fresh["data"]!["rolePermissionPreview"]!["permissionRevision"], reviewed)).ShouldBe(HttpStatusCode.OK);
        Verify(rename ? "Reviewed" : winner, reviewed);
    }

    [Fact]
    public async Task DefaultMigrationReportsBothHistoricalChoicesThenLinksTheReviewedRoleOnce()
    {
        var code = "legacy_" + ObjectId.GenerateNewId();
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(code);
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var a = setup.Attach(new Role("first"));
        var b = setup.Attach(new Role("second"));
        await setup.SaveChanges();
        var roles = setup.DbContext.Collection<Role>();
        var choices = setup.DbContext.Collection<DefaultRoleSelection>();
        var migration = new _639335332363579034_default_role_selection();
        async Task Run()
        {
            using var scope = RootService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await migration.UpgradeAsync(uow);
            await uow.SaveChanges();
        }

        await roles.UpdateManyAsync(r => r.TenantCode == code, Builders<Role>.Update.Set(r => r.IsDefault, true));
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(Run);
            error.Message.ShouldContain(code);
            error.Message.ShouldContain(a.Id);
            error.Message.ShouldContain(b.Id);
            (await choices.Find(x => x.TenantCode == code).ToListAsync()).ShouldBeEmpty();
        }
        finally
        {
            await roles.UpdateOneAsync(r => r.Id == b.Id, Builders<Role>.Update.Set(r => r.IsDefault, false));
        }
        await Run();
        await Run();
        (await choices.Find(x => x.TenantCode == code).SingleAsync()).RoleId.ShouldBe(a.Id);
        (await roles.Find(r => r.TenantCode == code && r.IsDefault).SingleAsync()).Id.ShouldBe(a.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParallelFirstDefaultsChooseOnlyOneRole(bool afterDelete)
    {
        var tenant = "defaults_" + ObjectId.GenerateNewId();
        using var selection = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenant);
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var left = setup.Attach(new Role("left"));
        var right = setup.Attach(new Role("right"));
        await setup.SaveChanges();
        if (afterDelete)
        {
            var former = setup.Attach(new Role("former"));
            former.MakeDefault();
            await setup.SaveChanges();
            await former.DeleteAsync();
            await setup.SaveChanges();
        }

        using var first = RootService.CreateScope();
        using var second = RootService.CreateScope();
        var one = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var two = second.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var a = first.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        using var b = second.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        one.Query<IRole>().Single(x => x.Id == left.Id).MakeDefault();
        two.Query<IRole>().Single(x => x.Id == right.Id).MakeDefault();
        await one.SaveChanges();
        var failure = await Record.ExceptionAsync(() => two.SaveChanges());
        var saved = await setup.DbContext.Collection<Role>().Find(x => x.TenantCode == tenant && x.IsDefault).ToListAsync();
        saved.Select(x => x.Id).ShouldBe([left.Id]);
        failure.ShouldNotBeNull();
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        handler.Handle(handler.CreateUnexpectedError(failure).Build()).Code.ShouldBe(GeexExceptionType.Conflict.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRoleCodesAreUniqueWithinEachTenant(bool host)
    {
        var code = "unique_" + ObjectId.GenerateNewId();
        var tenant = host ? "" : code;
        using var first = RootService.CreateScope();
        using var current = first.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var winner = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = winner.Attach(new Role(code));
        using var second = RootService.CreateScope();
        using var same = second.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var competing = second.ServiceProvider.GetRequiredService<IUnitOfWork>();
        competing.DbContext.Session.StartTransaction();
        var roles = competing.DbContext.Collection<Role>();
        // Both requests have read the same empty snapshot before the first one commits.
        (await roles.Find(competing.DbContext.Session, r => r.Code == code).AnyAsync()).ShouldBeFalse();
        competing.Attach(new Role(code));
        await winner.SaveChanges();
        var conflict = await Should.ThrowAsync<MongoException>(() => competing.SaveChanges());
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        var error = handler.Handle(handler.CreateUnexpectedError(conflict).Build());
        error.Code.ShouldBe(GeexExceptionType.Conflict.Value);
        if (conflict is MongoCommandException command) command.Code.ShouldBe(112);
        else
        {
            conflict.ShouldBeOfType<MongoWriteException>().WriteError.Category
                .ShouldBe(ServerErrorCategory.DuplicateKey);
            error.Message.ShouldContain("角色编码");
        }

        using var other = RootService.CreateScope();
        using var foreign = other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code + "_other");
        var work = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var independent = work.Attach(new Role(code));
        await work.SaveChanges();
        var saved = await roles.Find(r => r.Code == code).ToListAsync();
        saved.Select(r => r.Id).Order().ShouldBe(new[] { original.Id, independent.Id }.Order());
    }

    private async Task<(string roleId, string userId, string username)> CreateMember()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var name = "grants" + ObjectId.GenerateNewId();
        var role = work.Create(new CreateRoleRequest { RoleCode = name, RoleName = name });
        var user = work.Create(new CreateUserRequest
        {
            Username = name, Nickname = name, Password = "Local-test-1", RoleIds = [role.Id]
        });
        await work.SaveChanges();
        return (role.Id, user.Id, name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Membership_reads_on_disconnected_instances_see_only_committed_assignments(bool reverse)
    {
        var (role, user, _) = await CreateMember();
        var cache = ActivatorUtilities.CreateInstance<CasbinPolicyCache>(ScopedService);
        IRbacEnforcer reader = ActivatorUtilities.CreateInstance<RbacEnforcer>(ScopedService, cache);
        bool Assigned(IRbacEnforcer enforcer) => reverse
            ? enforcer.GetUsersForRole(role).Contains(user)
            : enforcer.GetRolesForUser(user).Contains(role);
        cache.Reload();
        Assigned(reader).ShouldBeTrue();
        foreach (var commit in new[] { false, true })
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            _ = work.StartExplicitTransaction();
            work.Query<IUser>().Single(x => x.Id == user).AssignRoles([]);
            Assigned(work.GetEnforcer()).ShouldBeFalse();
            await work.SaveChanges();
            Assigned(reader).ShouldBeTrue();
            if (commit) await work.CommitExplicitTransaction();
            else await work.DbContext.AbortTransactionAsync();
            Assigned(reader).ShouldBe(!commit);
        }
    }

    [Fact]
    public async Task Reload_and_remote_invalidation_see_imported_rules_without_losing_pending_membership()
    {
        var (role, user, _) = await CreateMember();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        IRbacEnforcer local = work.GetEnforcer();
        var cache = ActivatorUtilities.CreateInstance<CasbinPolicyCache>(ScopedService);
        IRbacEnforcer remote = ActivatorUtilities.CreateInstance<RbacEnforcer>(ScopedService, cache);
        var receiver = ActivatorUtilities.CreateInstance<PolicyInvalidation>(ScopedService, cache);
        await receiver.StartAsync(default);
        try
        {
            local.Enforce(user, QueryUsers).ShouldBeFalse();
            remote.Enforce(user, QueryUsers).ShouldBeFalse();
            // Import directly, without touching the role revision or invoking a work-unit callback.
            await work.DbContext.Collection<CasbinRule>().InsertOneAsync(new CasbinRule
            {
                PType = "p", V0 = role, V1 = QueryUsers.Mod, V2 = QueryUsers.Obj, V3 = QueryUsers.Field,
                CreatedOn = DateTimeOffset.UtcNow
            });
            work.Query<IUser>().Single(row => row.Id == user).AssignRoles([]);
            local.Reload();
            local.GetRolesForUser(user).ShouldNotContain(role);
            local.GetUsersForRole(role).ShouldNotContain(user);
            local.Enforce(user, QueryUsers).ShouldBeTrue();
            remote.Enforce(user, QueryUsers).ShouldBeFalse();
            await ScopedService.GetRequiredService<PolicyInvalidation>().PublishAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!remote.Enforce(user, QueryUsers)) await Task.Delay(20, timeout.Token);
            remote.GetRolesForUser(user).ShouldContain(role);
        }
        finally
        {
            await receiver.StopAsync(default);
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public Task Policy_invalidation_requires_a_membership_change(bool remove, int expected) =>
        AssertPolicyNotifications((work, role, user) =>
        {
            work.Query<IUser>().Single(x => x.Id == user).AssignRoles(remove ? [] : [role]);
            return Task.CompletedTask;
        }, expected);

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public Task Policy_invalidation_requires_a_grant_change(bool add, int expected) =>
        AssertPolicyNotifications(async (work, role, _) =>
        {
            await work.Request(new AuthorizeRequest
            {
                Target = role, AuthorizeTargetType = AuthorizeTargetType.Role,
                PermissionRevision = work.GetEnforcer().ReadRoleGrants(role).Revision,
                AllowedPermissions = add ? [QueryUsers] : []
            });
        }, expected);

    [Fact]
    public Task Policy_invalidation_includes_role_availability_without_rule_changes() =>
        AssertPolicyNotifications((work, roleId, _) =>
        {
            var role = work.Query<Role>().Single(x => x.Id == roleId);
            role.UpdateRole(new UpdateRoleRequest { Id = roleId, Revision = role.Revision, IsEnabled = false });
            return Task.CompletedTask;
        }, 1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Policy_invalidation_is_published_once_after_the_outer_commit_and_never_on_rollback(bool commit) =>
        AssertPolicyNotifications(async (work, role, user) =>
        {
            var member = work.Query<IUser>().Single(x => x.Id == user);
            member.AssignRoles([]);
            await work.SaveChanges();
            member.AssignRoles(role);
        }, commit ? 1 : 0, commit);

    private async Task AssertPolicyNotifications(Func<IUnitOfWork, string, string, Task> change, int expected, bool commit = true)
    {
        var (role, user, _) = await CreateMember();
        var subscriber = ScopedService.GetRequiredService<IRedisDatabase>().Database.Multiplexer.GetSubscriber();
        var channel = RedisChannel.Literal(GeexSubscriptionTopics.Prefix(
            ScopedService.GetRequiredService<GeexCoreModuleOptions>(),
            ScopedService.GetRequiredService<IHostEnvironment>().EnvironmentName) + "authorization:invalidate");
        var messages = await subscriber.SubscribeAsync(channel);
        try
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            _ = work.StartExplicitTransaction();
            await change(work, role, user);
            await work.SaveChanges();
            await ExpectMessages(0);
            if (commit) await work.CommitExplicitTransaction();
            else await work.DbContext.AbortTransactionAsync();
            await ExpectMessages(expected);
        }
        finally
        {
            await messages.UnsubscribeAsync();
        }

        async Task ExpectMessages(int count)
        {
            // A marker on the same Redis channel bounds the preceding publications without a timing assumption.
            var marker = Guid.NewGuid().ToString("N");
            await subscriber.PublishAsync(channel, marker);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var received = 0;
            while ((await messages.ReadAsync(timeout.Token)).Message != marker) received++;
            received.ShouldBe(count);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_replacement_of_host_permissions_cannot_merge_disjoint_grants(bool role)
    {
        var (roleId, userId, _) = await CreateMember();
        var subject = role ? roleId : userId;
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        var revision = role ? enforcer.ReadRoleGrants(roleId).Revision : enforcer.ReadUserGrants(userId).Revision;
        AuthorizeRequest Request(AppPermission grant) => new()
        {
            PermissionRevision = revision,
            Target = subject, AuthorizeTargetType = role ? AuthorizeTargetType.Role : AuthorizeTargetType.User,
            AllowedPermissions = [grant]
        };

        using var first = RootService.CreateScope();
        using var second = RootService.CreateScope();
        var winner = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var competing = second.ServiceProvider.GetRequiredService<IUnitOfWork>();
        competing.DbContext.Session.StartTransaction();
        await competing.Request(Request(QueryRoles));
        await winner.Request(Request(QueryUsers));
        await winner.SaveChanges();
        var error = await Record.ExceptionAsync(() => competing.SaveChanges());

        using var read = RootService.CreateScope();
        var rules = read.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<CasbinRule>();
        var saved = await rules.Find(rule => rule.PType == "p" && rule.V0 == subject).ToListAsync();
        saved.Select(rule => $"{rule.V1}_{rule.V2}_{rule.V3}").ShouldBe([QueryUsers.Value]);
        error.ShouldNotBeNull();
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        handler.Handle(handler.CreateUnexpectedError(error).Build()).Code.ShouldBe(GeexExceptionType.Conflict.Value);
    }

    [Fact]
    public async Task ReassigningRolesAndPermissionsPreservesUnchangedRuleIds()
    {
        var (role, user, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var rules = work.DbContext.Collection<CasbinRule>();
        var membership = await rules.Find(x => x.PType == "g" && x.V0 == user).SingleAsync();
        // Existing policies written directly by the adapter can lack a modification timestamp.
        var existing = new CasbinRule
        {
            PType = "p", V0 = role, V1 = QueryUsers.Mod, V2 = QueryUsers.Obj, V3 = QueryUsers.Field,
            CreatedOn = DateTimeOffset.UtcNow
        };
        await rules.InsertOneAsync(existing);

        work.Query<IUser>().Single(x => x.Id == user).AssignRoles(role);
        await work.Request(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = work.GetEnforcer().ReadRoleGrants(role).Revision, AllowedPermissions = [QueryUsers, QueryRoles]
        });
        await work.SaveChanges();

        (await rules.Find(x => x.PType == "g" && x.V0 == user).SingleAsync()).Id.ShouldBe(membership.Id);
        var saved = await rules.Find(x => x.PType == "p" && x.V0 == role).ToListAsync();
        saved.Count.ShouldBe(2);
        saved.Single(x => x.V3 == QueryUsers.Field && x.V2 == QueryUsers.Obj).Id.ShouldBe(existing.Id);
        saved.ShouldContain(x => x.V3 == QueryRoles.Field && x.V2 == QueryRoles.Obj);
    }

    [Fact]
    public async Task LastGrantWinsAcrossSavesAndCacheWaitsForCommit()
    {
        var (role, user, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var db = work.DbContext;
        var rules = db.Collection<CasbinRule>();
        Task Set(params AppPermission[] permissions) => work.Request(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = work.GetEnforcer().ReadRoleGrants(role).Revision, AllowedPermissions = [.. permissions]
        });

        await using (work.StartExplicitTransaction())
        {
            await Set(QueryUsers);
            await Set(QueryRoles);
            await work.SaveChanges();
            (await rules.Find(db.Session, x => x.PType == "p" && x.V0 == role).SingleAsync()).V2.ShouldBe(QueryRoles.Obj);
            await Set();
            await work.SaveChanges();
            (await rules.Find(db.Session, x => x.PType == "p" && x.V0 == role).AnyAsync()).ShouldBeFalse();
            await Set(QueryUsers);
            await work.SaveChanges();
            enforcer.Enforce(user, QueryUsers).ShouldBeFalse();
            (await rules.Find(x => x.PType == "p" && x.V0 == role).AnyAsync()).ShouldBeFalse();
            await Set(QueryRoles);
            await work.CommitExplicitTransaction();
        }

        (await rules.Find(x => x.PType == "p" && x.V0 == role).SingleAsync()).V2.ShouldBe(QueryUsers.Obj);
        enforcer.Enforce(user, QueryUsers).ShouldBeTrue();
        enforcer.Enforce(user, QueryRoles).ShouldBeFalse();

        await work.SaveChanges();
        (await rules.Find(x => x.PType == "p" && x.V0 == role).SingleAsync()).V2.ShouldBe(QueryRoles.Obj);
        enforcer.Enforce(user, QueryUsers).ShouldBeFalse();
        enforcer.Enforce(user, QueryRoles).ShouldBeTrue();
    }

    [Fact]
    public async Task LaterSaveHookCanReplaceAnAlreadyPreparedGrant()
    {
        var (role, user, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Task Set(AppPermission grant) => work.Request(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = work.GetEnforcer().ReadRoleGrants(role).Revision, AllowedPermissions = [grant]
        });
        await Set(QueryUsers);
        work.PreSaveChanges += () => Set(QueryRoles);
        await work.SaveChanges();

        var rules = work.DbContext.Collection<CasbinRule>();
        (await rules.Find(x => x.PType == "p" && x.V0 == role).SingleAsync()).V2.ShouldBe(QueryRoles.Obj);
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        enforcer.Enforce(user, QueryUsers).ShouldBeFalse();
        enforcer.Enforce(user, QueryRoles).ShouldBeTrue();
    }

    [Fact]
    public async Task ClearingMembershipDuringSaveEnlistsTheChangeInATransaction()
    {
        var (_, user, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = work.Query<IUser>().Single(x => x.Id == user);
        var rules = work.DbContext.Collection<CasbinRule>();
        work.PreSaveChanges += () =>
        {
            member.AssignRoles([]);
            return Task.CompletedTask;
        };
        await work.SaveChanges();
        (await rules.Find(x => x.PType == "g" && x.V0 == user).AnyAsync()).ShouldBeFalse();
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Single(x => x.Id == user).RoleIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task MembershipRequiresTransactionsEvenWhenRemovingAllRoles()
    {
        var (role, user, _) = await CreateMember();
        using var other = RootService.CreateScope();
        var unsupported = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
        unsupported.DbContext.SupportTransaction = false;
        unsupported.Query<IUser>().Single(x => x.Id == user).AssignRoles([]);
        await Should.ThrowAsync<InvalidOperationException>(() => unsupported.SaveChanges());
        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var rules = check.DbContext.Collection<CasbinRule>();
        (await rules.Find(x => x.PType == "g" && x.V0 == user).SingleAsync()).V1.ShouldBe(role);
        check.Query<IUser>().Single(x => x.Id == user).RoleIds.ShouldBe([role]);
    }

    [Fact]
    public async Task WildcardSubjectCannotGrantAccessEvenFromStoredRules()
    {
        var (roleId, userId, username) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var rules = work.DbContext.Collection<CasbinRule>();
        var policy = new CasbinRule
        {
            PType = "p", V0 = "*", V1 = QueryUsers.Mod, V2 = QueryUsers.Obj, V3 = QueryUsers.Field,
            CreatedOn = DateTimeOffset.UtcNow
        };
        var link = new CasbinRule { PType = "g", V0 = userId, V1 = "*", CreatedOn = DateTimeOffset.UtcNow };
        await rules.InsertManyAsync([policy, link]);
        try
        {
            var cache = scope.ServiceProvider.GetRequiredService<CasbinPolicyCache>();
            cache.Reload();
            enforcer.GetRolesForUser(userId).ShouldNotContain("*");
            enforcer.GetEnabledRolesForUser(userId).ShouldNotContain("*");
            using var member = UserClient(username);
            var (me, _) = await member.PostGqlRequest("query { myPermissions currentUser { ... on IUser { permissions } } }");
            var (response, _) = await SuperAdminClient.PostGqlRequest(Details, new { userId });
            var detail = ReadDetails(response).Single(x => x.Permission == QueryUsers.Value);
            var granted = enforcer.Enforce(userId, QueryUsers);
            await TestExtensions.WriteBusinessEvidence(nameof(WildcardSubjectCannotGrantAccessEvenFromStoredRules),
                new { roleId, userId, granted, detail, me });
            granted.ShouldBeFalse();
            detail.Granted.ShouldBeFalse();
            detail.Direct.ShouldBeFalse();
            detail.Roles.ShouldBeEmpty();
            enforcer.GetPermissionSources(userId).ShouldNotContainKey(QueryUsers.Value);
            me["data"]!["myPermissions"].Deserialize<string[]>()!.ShouldNotContain(QueryUsers.Value);
            me["data"]!["currentUser"]!["permissions"].Deserialize<string[]>()!.ShouldNotContain(QueryUsers.Value);
            enforcer.Enforce(GeexConstants.SuperAdminId, QueryUsers).ShouldBeTrue();
            await Authorize(roleId, "Role", QueryUsers);
            enforcer.Enforce(userId, QueryUsers).ShouldBeTrue();
            enforcer.GetPermissionSources(userId)[QueryUsers.Value].ShouldBe([roleId]);
            await Authorize(userId, "User", QueryUsers);
            await Authorize(roleId, "Role");
            enforcer.GetPermissionSources(userId)[QueryUsers.Value].ShouldBe([userId]);
        }
        finally
        {
            await rules.DeleteManyAsync(x => x.Id == policy.Id || x.Id == link.Id);
            scope.ServiceProvider.GetRequiredService<CasbinPolicyCache>().Reload();
        }
    }

    [Fact]
    public async Task PermissionWritesRequireAConcreteSubject()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        await Should.ThrowAsync<BusinessException>(() => work.Request(new AuthorizeRequest
        {
            Target = "*", AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = "invalid", AllowedPermissions = [QueryUsers]
        }));
        Should.Throw<BusinessException>(() => enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = "*", AuthorizeTargetType = AuthorizeTargetType.User, PermissionRevision = "invalid", AllowedPermissions = [QueryUsers]
        }));
        Should.Throw<BusinessException>(() => enforcer.SetRoles("*", []));
        Should.Throw<BusinessException>(() => enforcer.SetRoles(ObjectId.GenerateNewId().ToString(), ["*"]));
    }

    [Theory]
    [InlineData("name: \"Renamed\"")]
    [InlineData("code: \"newcode\"")]
    [InlineData("isEnabled: false")]
    [InlineData("delete")]
    public async Task BuiltInRolesKeepIdentityAndAvailability(string patch)
    {
        var code = "sys" + ObjectId.GenerateNewId();
        string id, ordinary;
        using (var setup = RootService.CreateScope())
        {
            var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            id = uow.Attach(new Role(code, code, isStatic: true)).Id;
            ordinary = uow.Attach(new Role(code + "2")).Id;
            await uow.SaveChanges();
        }
        await Authorize(id, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        var revision = await admin.ReadIdentityRevision("roles", id);
        var mutation = patch == "delete"
            ? $$"""mutation { deleteRole(targets: [{id:"{{ordinary}}",revision:"{{await admin.ReadIdentityRevision("roles", ordinary)}}"}, {id:"{{id}}",revision:"{{revision}}"}]) }"""
            : $$"""mutation { updateRole(request: {id: "{{id}}", revision: "{{revision}}", {{patch}} }) { id } }""";
        var (result, _) = await admin.PostGqlRequest(mutation, ignoreError: true);
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Role>()
            .Where(x => x.Id == id || x.Id == ordinary).ToList();
        await TestExtensions.WriteBusinessEvidence(nameof(BuiltInRolesKeepIdentityAndAvailability),
            new { patch, result, roles = saved.Select(x => new { x.Id, x.Code, x.Name, x.IsEnabled, x.IsStatic }) });
        result["errors"].ShouldNotBeNull();
        ErrorCode(result).ShouldBe("VALIDATION_ERROR");
        saved.Count.ShouldBe(2);
        var role = saved.Single(x => x.Id == id);
        role.Name.ShouldBe(code);
        role.Code.ShouldBe(code);
        role.IsStatic.ShouldBeTrue();
        role.IsEnabled.ShouldBeTrue();
        role.Permissions.ShouldBe([QueryRoles.Value]);
    }

    [Fact]
    public async Task CopyOfBuiltInRoleCanBeEditedAndMembershipRemainsManageable()
    {
        var code = "sys" + ObjectId.GenerateNewId();
        string id;
        using (var setup = RootService.CreateScope())
        {
            var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            id = uow.Attach(new Role(code, code, isStatic: true)).Id;
            await uow.SaveChanges();
        }
        await Authorize(id, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        var (copied, _) = await admin.PostGqlRequest("""
            mutation($request: CopyRoleRequest!) { copyRole(request: $request) { id isStatic } }
            """, new { request = new { source = await ReadRoleTarget(admin, id), toRoleCode = code + "Copy" } });
        var copyId = copied["data"]!["copyRole"]!["id"]!.GetValue<string>();
        copied["data"]!["copyRole"]!["isStatic"]!.GetValue<bool>().ShouldBeFalse();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<Role>().Single(x => x.Id == copyId).Permissions.ShouldBe([QueryRoles.Value]);
        var user = work.Create(new CreateUserRequest { Username = code, Password = "Local-test-1", RoleIds = [id] });
        await work.SaveChanges();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        enforcer.Enforce(user.Id, QueryRoles).ShouldBeTrue();
        await Authorize(id, "Role");
        enforcer.Enforce(user.Id, QueryRoles).ShouldBeFalse();
        user.AssignRoles(copyId);
        await work.SaveChanges();
        enforcer.Enforce(user.Id, QueryRoles).ShouldBeTrue();
    }

    [Fact]
    public async Task RoleAndPermissionContractsOnlyExposeSupportedFields()
    {
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var schemaPath = Environment.GetEnvironmentVariable("GEEX_ROLE_SCHEMA");
        if (!string.IsNullOrEmpty(schemaPath)) await File.WriteAllTextAsync(schemaPath, executor.Schema.ToString());
        var (schema, _) = await SuperAdminClient.PostGqlRequest("""
            query {
              create: __type(name: "CreateRoleRequest") { inputFields { name } }
              update: __type(name: "UpdateRoleRequest") { inputFields { name } }
              copy: __type(name: "CopyRoleRequest") { inputFields { name type { kind } } }
              detail: __type(name: "UserPermissionDetail") { fields { name } }
            }
            """);
        foreach (var name in new[] { "create", "update" })
            schema["data"]![name]!["inputFields"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ShouldNotContain("isStatic");
        var copy = schema["data"]!["copy"]!["inputFields"]!.AsArray().ToDictionary(x => x!["name"]!.GetValue<string>());
        copy["toRoleCode"]!["type"]!["kind"]!.GetValue<string>().ShouldBe("NON_NULL");
        copy["toRoleName"]!["type"]!["kind"]!.GetValue<string>().ShouldBe("SCALAR");
        schema["data"]!["detail"]!["fields"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ShouldNotContain("global");
    }

    [Fact]
    public async Task LoginAloneDoesNotGrantIdentityOrTenantAdministration()
    {
        var (roleId, userId, username) = await CreateMember();
        using var guest = AnonymousClient;
        using var member = UserClient(username);
        var (me, _) = await member.PostGqlRequest("{ currentUser { id } }");
        me["data"]!["currentUser"]!["id"]!.GetValue<string>().ShouldBe(userId);

        async Task Denied(string selection)
        {
            var operation = new { query = $"mutation {{ target: {selection} }}" };
            using var unauthenticated = await guest.PostAsJsonAsync(GqlEndpoint, operation);
            unauthenticated.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, selection);
            using var forbidden = await member.PostAsJsonAsync(GqlEndpoint, operation);
            var (result, body) = await forbidden.ParseGraphQLResponse(ignoreError: true);
            forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{selection}: {body}");
            ErrorCode(result).ShouldBe("AUTH_NOT_AUTHORIZED", selection);
            (result["data"]?["target"]).ShouldBeNull(selection);
        }

        await Denied($$"""deleteUser(targets: [{id: "{{userId}}", revision: "old"}])""");
        await Denied($$"""deleteRole(targets: [{id: "{{roleId}}", revision: "old"}])""");
        await Denied("""deleteOrg(targets: [{id: "org", revision: "old"}], expectedIds: ["org"])""");
        await Denied("""updateOrg(request: { id: "org", revision: "old", name: "changed" }) { id }""");
        await Denied($$"""updateRole(request: { id: "{{roleId}}", revision: "old", name: "changed" }) { id }""");
        await Denied($$"""assignRoles(request: { roles: ["admin"], targets: [{id: "{{userId}}", revision: "old"}] })""");
        await Denied($$"""assignOrgs(request: { userOrgsMap: [{ userId: "{{userId}}", revision: "old", organizations: [{ id: "original", code: "root" }] }] })""");
        await Denied($$"""copyRole(request: { source: {id: "{{roleId}}", revision: "old"}, toRoleCode: "copied" }) { id }""");
        await Denied($$"""setRoleDefault(request: { roleId: "{{roleId}}", revision: "old", defaultRoleRevision: "old" })""");
        await Denied($$"""resetUserPassword(request: { userId: "{{userId}}", password: "denied" }) { id }""");
        await Denied("""importOrg(request: { orgItems: [{ code: "imported", name: "imported" }] }) { id }""");
        await Denied("""moveOrg(request: { id: "org", revision: "old", newParent: { id: "parent", code: "root" } })""");
        await Denied("fixUserOrg");
        await Denied("""setTenantAvailability(request: { code: "default", isEnabled: false, version: "denied" })""");
        await Denied($$"""changeOrganizationMembers(request: { organization: { id: "original", code: "root" }, userIds: ["{{userId}}"], add: true })""");
        await Denied($$"""transferOrganizationMembers(request: { sourceOrgId: "a", targetOrgId: "b", sourceOrgCode: "root", targetOrgCode: "target", members: [{ id: "{{userId}}", revision: "old" }] })""");
    }

    [Fact]
    public async Task HttpAndGraphqlRequireTheSameIdentityAndUserQueryPermission()
    {
        var (roleId, _, username) = await CreateMember();
        using var member = UserClient(username);
        using var anonymous = AnonymousClient;
        using var invalid = AnonymousClient;
        invalid.DefaultRequestHeaders.Add("Authorization", "Local invalid");

        async Task CheckAccess(HttpClient client, HttpStatusCode baseline, HttpStatusCode named)
        {
            using var normal = await client.GetAsync("/test/default-access");
            normal.StatusCode.ShouldBe(baseline);
            using var restricted = await client.GetAsync("/test/query-users");
            restricted.StatusCode.ShouldBe(named);
            using var list = await client.PostAsJsonAsync(GqlEndpoint, new { query = "{ users(take: 1) { totalCount } }" });
            list.StatusCode.ShouldBe(named);
            var (json, _) = await list.ParseGraphQLResponse(ignoreError: true);
            if (named == HttpStatusCode.OK)
                json["data"]!["users"]!["totalCount"]!.GetValue<int>().ShouldBeGreaterThan(0);
            else
                ErrorCode(json).ShouldBe("AUTH_NOT_AUTHORIZED");
        }

        await CheckAccess(anonymous, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        await CheckAccess(invalid, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        await CheckAccess(member, HttpStatusCode.OK, HttpStatusCode.Forbidden);
        await Authorize(roleId, "Role", QueryUsers);
        await CheckAccess(member, HttpStatusCode.OK, HttpStatusCode.OK);
    }

    private const string Details = """
        query($userId: String!) {
            userPermissionDetails(userId: $userId) {
                permissionRevision
                items { permission granted direct superAdmin roles { id name } }
            }
        }
        """;
    private const string Preview = """
        query($roleId: String, $allowedPermissions: [AppPermission!]!) {
            rolePermissionPreview(roleId: $roleId, allowedPermissions: $allowedPermissions) {
                permissionRevision before added removed memberCount affectedUsers { id username added removed }
            }
        }
        """;

    private static RolePermissionChange ReadPreview(JsonNode response) =>
        response["data"]!["rolePermissionPreview"].Deserialize<RolePermissionChange>(JsonSerializerOptions.Web).ShouldNotBeNull();

    private static UserPermissionDetail[] ReadDetails(JsonNode response) =>
        response["data"]!["userPermissionDetails"]!["items"].Deserialize<UserPermissionDetail[]>(JsonSerializerOptions.Web).ShouldNotBeNull();

    private static string ErrorCode(JsonNode response) =>
        response["errors"]![0]!["extensions"]!["code"]!.GetValue<string>();

    private async Task Authorize(string target, string authorizeTargetType, params AppPermission[] permissions)
        => await AuthorizeInTenant(null, target, authorizeTargetType, permissions);

    private async Task AuthorizeInTenant(string? tenant, string target, string authorizeTargetType, params AppPermission[] permissions)
    {
        using var admin = SuperAdminClient;
        if (tenant != null) admin.DefaultRequestHeaders.Add("__tenant", tenant);
        var permissionRevision = authorizeTargetType == "Role"
            ? await admin.ReadRoleGrantRevision(target)
            : await admin.ReadUserGrantRevision(target);
        var (data, _) = await admin.PostGqlRequest("mutation($request: AuthorizeRequest!) { authorize(request:$request) }",
            new { request = new { target, authorizeTargetType, permissionRevision, allowedPermissions = permissions.Select(x => x.Value).ToArray() } });
        data["data"]!["authorize"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoleAvailabilityOnAnotherInstanceFollowsOnlyCommittedChanges(bool tenant)
    {
        var name = "toggle_" + ObjectId.GenerateNewId();
        var code = tenant ? name : null;
        string roleId, memberId;
        using (var setup = RootService.CreateScope())
        {
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (code != null)
            {
                work.Create(new CreateTenantRequest { Code = code, Name = name });
                await work.SaveChanges();
            }
            using var selected = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            roleId = work.Create(new CreateRoleRequest
            {
                RoleCode = name, RoleName = name, AllowedPermissions = new List<AppPermission> { QueryUsers }
            }).Id;
            memberId = work.Create(new CreateUserRequest
            {
                Username = name, Nickname = name, Password = "Local-test-1", RoleIds = [roleId]
            }).Id;
            await work.Request(new AuthorizeRequest
            {
                Target = memberId, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [QueryRoles],
                PermissionRevision = work.GetEnforcer().ReadUserGrants(memberId).Revision
            });
            await work.SaveChanges();
        }

        // None of the three readers can benefit from another reader's refresh.
        IRbacEnforcer Observer() => ActivatorUtilities.CreateInstance<RbacEnforcer>(ScopedService,
            ActivatorUtilities.CreateInstance<CasbinPolicyCache>(ScopedService));
        var claims = Observer();
        var access = Observer();
        var details = Observer();
        void Check(bool enabled, bool direct = true)
        {
            claims.GetEnabledRolesForUser(memberId).Contains(roleId).ShouldBe(enabled);
            access.Enforce(memberId, QueryUsers).ShouldBe(enabled);
            access.Enforce(memberId, QueryRoles).ShouldBe(direct);
            var sources = details.GetPermissionSources(memberId);
            sources.ContainsKey(QueryUsers.Value).ShouldBe(enabled);
            if (enabled) sources[QueryUsers.Value].ShouldContain(roleId);
            sources.ContainsKey(QueryRoles.Value).ShouldBe(direct);
            if (direct) sources[QueryRoles.Value].ShouldContain(memberId);
            claims.GetRolesForUser(memberId).ShouldContain(roleId);
            claims.GetUsersForRole(roleId).ShouldContain(memberId);
        }

        async Task Toggle(bool enabled, bool commit, bool direct = true)
        {
            using var scope = RootService.CreateScope();
            using var selected = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            _ = work.StartExplicitTransaction();
            var role = work.Query<Role>().Single(x => x.Id == roleId);
            role.UpdateRole(new UpdateRoleRequest { Id = roleId, Revision = role.Revision, IsEnabled = enabled });
            await work.SaveChanges();
            Check(!enabled, direct);
            if (commit) await work.CommitExplicitTransaction();
            else await work.DbContext.AbortTransactionAsync();
        }

        Check(true);
        await Toggle(false, commit: false);
        Check(true);
        await Toggle(false, commit: true);
        Check(false);
        using (var writer = RootService.CreateScope())
        {
            using var selected = writer.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var work = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new AuthorizeRequest
            {
                Target = memberId, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [],
                PermissionRevision = work.GetEnforcer().ReadUserGrants(memberId).Revision
            });
            await work.SaveChanges();
        }
        Check(false, direct: false);
        await Toggle(true, commit: true, direct: false);
        Check(true, direct: false);
    }

    [Fact]
    public async Task RoleAvailabilitySuspendsGrantsWithoutLosingAssignmentsOrOtherSources()
    {
        var (roleId, userId, username) = await CreateMember();
        await Authorize(roleId, "Role", QueryUsers);
        await Authorize(userId, "User", QueryRoles);
        using var admin = SuperAdminClient;
        using var member = UserClient(username);
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();

        async Task AssertAccess(bool active)
        {
            var (me, _) = await member.PostGqlRequest("query { myPermissions }");
            var grants = me["data"]!["myPermissions"].Deserialize<string[]>().ShouldNotBeNull();
            grants.Contains(QueryUsers.Value).ShouldBe(active);
            grants.ShouldContain(QueryRoles.Value);
            enforcer.Enforce(userId, QueryUsers).ShouldBe(active);
            enforcer.Enforce(userId, QueryRoles).ShouldBeTrue();
            var (list, _) = await member.PostGqlRequest("query { users(take: 1) { totalCount } }", ignoreError: !active);
            (list["errors"] == null).ShouldBe(active);
            var (details, _) = await admin.PostGqlRequest(Details, new { userId });
            var detail = ReadDetails(details).Single(x => x.Permission == QueryUsers.Value);
            detail.Granted.ShouldBe(active);
            detail.Roles.Any(x => x.Id == roleId).ShouldBe(active);
            using var read = RootService.CreateScope();
            var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Query<IRole>().Single(x => x.Id == roleId);
            role.IsEnabled.ShouldBe(active);
            role.Permissions.ShouldContain(QueryUsers.Value);
            role.Users.Any(x => x.Id == userId).ShouldBeTrue();
            work.Query<IUser>().Single(x => x.Id == userId).RoleIds.ShouldContain(roleId);
        }

        await AssertAccess(true);
        const string update = "mutation($id: String!, $revision: String!, $enabled: Boolean!) { updateRole(request: { id: $id, revision: $revision, isEnabled: $enabled }) { id } }";
        await admin.PostGqlRequest(update, new { id = roleId, revision = await admin.ReadIdentityRevision("roles", roleId), enabled = false });
        await AssertAccess(false);
        ScopedService.GetRequiredService<CasbinPolicyCache>().Reload();
        await AssertAccess(false);
        await admin.PostGqlRequest(update, new { id = roleId, revision = await admin.ReadIdentityRevision("roles", roleId), enabled = true });
        await AssertAccess(true);
    }

    [Theory]
    [InlineData("deleteRole")]
    [InlineData("deleteOrg")]
    public async Task BatchDeletionRetainsEarlierRecordsAndGrantsWhenAMemberBlocksDeletion(string field)
    {
        var roles = field == "deleteRole";
        string first, second, userId;
        var suffix = ObjectId.GenerateNewId().ToString();
        var one = "empty" + suffix;
        var two = "assigned" + suffix;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (roles)
            {
                first = work.Create(new CreateRoleRequest { RoleCode = one, RoleName = one }).Id;
                second = work.Create(new CreateRoleRequest { RoleCode = two, RoleName = two }).Id;
            }
            else
            {
                first = (await work.Request(CreateOrgRequest.New(one, one, OrgTypeEnum.Default))).Id;
                second = (await work.Request(CreateOrgRequest.New(two, two, OrgTypeEnum.Default))).Id;
            }
            userId = (work.Create(new CreateUserRequest
            {
                Username = "member" + suffix, Password = "Member-1!",
                RoleIds = roles ? [second] : [], Organizations = roles ? [] : [new(second, two)]
            })).Id;
            await work.SaveChanges();
        }

        if (roles) await Authorize(first, "Role", QueryUsers);
        using var client = SuperAdminClient;
        var kind = roles ? "roles" : "orgs";
        var targets = new[]
        {
            new { id = first, revision = await client.ReadIdentityRevision(kind, first) },
            new { id = second, revision = await client.ReadIdentityRevision(kind, second) }
        };
        var deletion = roles ? "mutation($targets:[RevisionTargetInput!]!) { deleteRole(targets:$targets) }"
            : "mutation($targets:[RevisionTargetInput!]!, $ids:[String!]!) { deleteOrg(targets:$targets, expectedIds:$ids) }";
        var (result, _) = await client.PostGqlRequest(deletion,
            new { targets, ids = new[] { first, second } }, ignoreError: true);
        ErrorCode(result).ShouldBe("VALIDATION_ERROR");
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = saved.Query<IUser>().Single(u => u.Id == userId);
        if (roles)
        {
            saved.Query<IRole>().Count(r => r.Id == first || r.Id == second).ShouldBe(2);
            member.RoleIds.ShouldContain(second);
            ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(first, QueryUsers).ShouldBeTrue();
        }
        else
        {
            saved.Query<IOrg>().Count(o => o.Id == first || o.Id == second).ShouldBe(2);
            member.OrgCodes.ShouldContain(two);
        }
    }

    [Fact]
    public async Task AnonymousChangePasswordMustRejectInsteadOfReturningSuccess()
    {
        using var client = AnonymousClient;
        var (result, _) = await client.PostGqlRequest(
            """mutation { changePassword(request: { originPassword: "password", newPassword: "replacement" }) }""",
            new { }, ignoreError: true);
        result["errors"].ShouldNotBeNull();
        ErrorCode(result).ShouldBeOneOf("AUTH_NOT_AUTHENTICATED", "AUTH_NOT_AUTHORIZED");
        (result["data"]?["changePassword"]).ShouldBeNull();
    }

    [Theory]
    [InlineData("deleteUser")]
    [InlineData("deleteRole")]
    [InlineData("deleteOrg")]
    [InlineData("assignRoles")]
    [InlineData("assignOrgs")]
    public async Task StaleIdentityReviewRejectsWholeCommand(string action)
    {
        var key = "review" + ObjectId.GenerateNewId();
        using var seed = RootService.CreateScope();
        var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = work.Attach(new Role(key));
        var org = work.Attach(new Org(key, key));
        var user = work.Create(new CreateUserRequest { Username = key, Password = "Member-1!" });
        var other = work.Create(new CreateUserRequest { Username = key + "b", Password = "Member-1!" });
        await work.SaveChanges();
        using var client = SuperAdminClient;
        var id = action == "deleteRole" ? role.Id : action == "deleteOrg" ? org.Id : user.Id;
        var reviewed = action == "deleteRole" ? role.Revision : action == "deleteOrg" ? org.Revision : user.Revision;
        var edit = action switch
        {
            "deleteRole" => """updateRole(request:{id:$id,revision:$revision,name:"Updated"})""",
            "deleteOrg" => """updateOrg(request:{id:$id,revision:$revision,name:"Updated"})""",
            "assignRoles" => $$"""editUser(request:{id:$id,revision:$revision,roleIds:["{{role.Id}}"]})""",
            "assignOrgs" => $$"""editUser(request:{id:$id,revision:$revision,organizations:[{id:"{{org.Id}}",code:"{{key}}"}]})""",
            _ => """editUser(request:{id:$id,revision:$revision,nickname:"Updated"})"""
        };
        await client.PostGqlRequest($"mutation($id:String!, $revision:String!) {{ {edit} {{ id }} }}", new { id, revision = reviewed });
        var operation = action switch
        {
            "deleteUser" => $$"""deleteUser(targets:[{id:"{{other.Id}}",revision:"{{other.Revision}}"},{id:"{{id}}",revision:"{{reviewed}}"}])""",
            "deleteRole" => $$"""deleteRole(targets:[{id:"{{id}}",revision:"{{reviewed}}"}])""",
            "deleteOrg" => $$"""deleteOrg(targets:[{id:"{{id}}",revision:"{{reviewed}}"}],expectedIds:["{{id}}"])""",
            "assignRoles" => $$"""assignRoles(request:{targets:[{id:"{{id}}",revision:"{{reviewed}}"}],roles:[]})""",
            _ => $$"""assignOrgs(request:{userOrgsMap:[{userId:"{{id}}",revision:"{{reviewed}}",organizations:[]}]})"""
        };
        var (rejected, _) = await client.PostGqlRequest($"mutation {{ {operation} }}", ignoreError: true);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<Role>().Any(x => x.Id == role.Id).ShouldBeTrue();
        saved.Query<Org>().Any(x => x.Id == org.Id).ShouldBeTrue();
        saved.Query<User>().Count(x => x.Id == user.Id || x.Id == other.Id).ShouldBe(2);
        var member = saved.Query<User>().Single(x => x.Id == user.Id);
        if (action == "assignRoles") member.RoleIds.ShouldContain(role.Id);
        if (action == "assignOrgs") member.OrgCodes.ShouldContain(key);
        ErrorCode(rejected).ShouldBe("Conflict");
    }

    [Fact]
    public async Task DeleteRoleRequiresNoMembersAndRemovesItsGrants()
    {
        var (roleId, userId, _) = await CreateMember();
        await Authorize(roleId, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        const string delete = "mutation($id: String!, $revision: String!) { deleteRole(targets: [{id:$id,revision:$revision}]) }";
        var (blocked, _) = await admin.PostGqlRequest(delete, new { id = roleId, revision = await admin.ReadIdentityRevision("roles", roleId) }, ignoreError: true);
        blocked["errors"].ShouldNotBeNull();
        await admin.PostGqlRequest("mutation($id: String!, $revision: String!) { editUser(request: { id: $id, revision: $revision, roleIds: [] }) { id } }",
            new { id = userId, revision = await admin.ReadIdentityRevision("users", userId) });
        var (removed, _) = await admin.PostGqlRequest(delete, new { id = roleId, revision = await admin.ReadIdentityRevision("roles", roleId) });
        removed["data"]!["deleteRole"]!.GetValue<bool>().ShouldBeTrue();
        using var read = RootService.CreateScope();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IRole>().Any(x => x.Id == roleId).ShouldBeFalse();
        uow.DbContext.Collection<CasbinRule>().Find(x => x.V0 == roleId || x.PType == "g" && x.V1 == roleId)
            .ToList().ShouldBeEmpty();
        ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(roleId, QueryRoles).ShouldBeFalse();
    }

    [Theory]
    [InlineData("query { orgs(take: 1) { totalCount } }")]
    [InlineData("mutation { updateOrg(request: { id: \"ID\", revision: \"old\", name: \"other\" }) { id } }")]
    [InlineData("mutation { moveOrg(request: { id: \"ID\", revision: \"old\", newParent: null }) }")]
    [InlineData("mutation { importOrg(request: { orgItems: [] }) { id } }")]
    [InlineData("query { orgDeletionScope(ids: [\"ID\"]) }")]
    [InlineData("mutation { deleteOrg(targets: [{id: \"ID\", revision: \"old\"}], expectedIds: [\"ID\"]) }")]
    [InlineData("mutation { updateRole(request: { id: \"ROLE\", revision: \"old\", name: \"other\" }) { id } }")]
    [InlineData("mutation { deleteRole(targets: [{id: \"ID\", revision: \"old\"}]) }")]
    [InlineData("mutation { setRoleDefault(request: { roleId: \"ROLE\", revision: \"old\", defaultRoleRevision: \"old\" }) }")]
    [InlineData("mutation { copyRole(request: { source: {id: \"ROLE\", revision: \"old\"}, toRoleCode: \"target\" }) { id } }")]
    [InlineData("query { roleCopyPreview(source: {id: \"ROLE\", revision: \"old\"}, toRoleCode: \"target\") { targetId } }")]
    [InlineData("mutation { assignRoles(request: { targets: [{id: \"ID\", revision: \"old\"}], roles: [] }) }")]
    [InlineData("mutation { assignOrgs(request: { userOrgsMap: [{ userId: \"ID\", revision: \"old\", organizations: [] }] }) }")]
    [InlineData("mutation { resetUserPassword(request: { userId: \"ID\", password: \"test-1!\" }) { id } }")]
    [InlineData("mutation { deleteUser(targets: [{id: \"ID\", revision: \"old\"}]) }")]
    [InlineData("mutation { importUsers(request: { rows: [] }) { createdCount } }")]
    [InlineData("query { previewUserImport(request: { rows: [] }) { errors { message } } }")]
    public async Task UngrantedIdentityOperationIsRejectedBeforeReadingOrChangingData(string operation)
    {
        var (role, id, name) = await CreateMember();
        using var member = UserClient(name);
        var (result, _) = await member.PostGqlRequest(operation.Replace("ID", id).Replace("ROLE", role).Replace("NAME", name),
            new { }, ignoreError: true);
        ErrorCode(result).ShouldBe("AUTH_NOT_AUTHORIZED");
        using var read = RootService.CreateScope();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IUser>().Single(x => x.Id == id).RoleIds.ShouldContain(role);
        uow.Query<IRole>().Single(x => x.Id == role).Name.ShouldBe(name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingDefaultThroughRoleFormsRequiresTheSeparatePermission(bool create)
    {
        var (id, editor, username) = await CreateMember();
        var code = "default" + ObjectId.GenerateNewId();
        var revision = await SuperAdminClient.ReadIdentityRevision("roles", id);
        var current = await SuperAdminClient.ReadDefaultRoleRevision();
        var operation = create
            ? $$"""mutation { createRole(request: { roleCode: "{{code}}", roleName: "{{code}}", isDefault: true, defaultRoleRevision: "{{current}}" }) { id isDefault } }"""
            : $$"""mutation { updateRole(request: { id: "{{id}}", revision: "{{revision}}", isDefault: false, defaultRoleRevision: "{{current}}" }) { id isDefault } }""";
        var basic = create ? IdentityPermission.RolePermission.Create : IdentityPermission.RolePermission.Edit;
        await Authorize(editor, "User", basic);
        using var member = UserClient(username);
        var (denied, _) = await member.PostGqlRequest(operation, new { }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(editor, "User", basic, IdentityPermission.RolePermission.SetDefault);
        var (allowed, _) = await member.PostGqlRequest(operation);
        var result = allowed["data"]![create ? "createRole" : "updateRole"]!;
        var roleId = result["id"]!.GetValue<string>();
        result["isDefault"]!.GetValue<bool>().ShouldBe(create);
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<IRole>().Single(x => x.Id == roleId).IsDefault.ShouldBe(create);
    }

    [Theory]
    [InlineData("createUser")]
    [InlineData("importUsers")]
    [InlineData("previewUserImport")]
    public async Task UserCreationRequiresEachRelationshipGrantWhenSpecified(string field)
    {
        var (_, actor, name) = await CreateMember();
        var (roleId, _, roleCode) = await CreateMember();
        var code = "org" + ObjectId.GenerateNewId();
        string orgId;
        using (var seed = RootService.CreateScope())
        {
            var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
            orgId = work.Attach(new Org(code, code)).Id;
            await work.SaveChanges();
        }

        var username = "new" + ObjectId.GenerateNewId();
        var password = "Initial123!".ToMd5();
        var organizations = new[] { new { id = orgId, code } };
        var rows = new[] { new { rowNumber = 2, username, password, orgCodes = new[] { code }, roleCodes = new[] { roleCode } } };
        var create = field == "createUser";
        var preview = field == "previewUserImport";
        var basic = create ? IdentityPermission.UserPermission.Create : IdentityPermission.UserPermission.Import;
        var operation = create
            ? "mutation($request: CreateUserRequest!) { createUser(request: $request) { id } }"
            : preview
                ? "query($request: PreviewUserImportRequest!) { previewUserImport(request: $request) { errors { message } } }"
                : "mutation($request: ImportUsersRequest!) { importUsers(request: $request) { createdCount errors { message } } }";
        object request = create
            ? new { username, password, organizations, roleIds = new[] { roleId } }
            : preview ? new { rows }
            : new { rows, references = new { organizations, roles = new[] { new { id = roleId, code = roleCode } } } };
        using var member = UserClient(name);
        foreach (var single in new[] { IdentityPermission.UserPermission.AssignOrgs, IdentityPermission.UserPermission.AssignRoles })
        {
            await Authorize(actor, "User", basic, single);
            var (rejected, _) = await member.PostGqlRequest(operation, new { request }, ignoreError: true);
            rejected["errors"].ShouldNotBeNull();
            ErrorCode(rejected).ShouldBe("AUTH_NOT_AUTHORIZED");
        }

        await Authorize(actor, "User", basic, IdentityPermission.UserPermission.AssignOrgs, IdentityPermission.UserPermission.AssignRoles);
        var (accepted, _) = await member.PostGqlRequest(operation, new { request });
        if (!create) accepted["data"]![field]!["errors"]!.AsArray().ShouldBeEmpty();
        using var read = RootService.CreateScope();
        var created = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().SingleOrDefault(x => x.Username == username);
        if (preview) created.ShouldBeNull();
        else
        {
            created.ShouldNotBeNull().RoleIds.ShouldContain(roleId);
            created.OrgCodes.ShouldContain(code);
        }
    }

    [Fact]
    public async Task CreatingAnOrgWithAMemberAlsoRequiresAssignmentPermission()
    {
        var (_, creator, name) = await CreateMember();
        var (_, target, _) = await CreateMember();
        var code = "team" + ObjectId.GenerateNewId();
        var basic = IdentityPermission.OrgPermission.Create;
        await Authorize(creator, "User", basic);
        using var client = UserClient(name);
        const string mutation = "mutation($request: CreateOrgRequest!) { createOrg(request: $request) { id } }";
        await client.PostGqlRequest(mutation, new { request = new { code = code + "1", name = "空组织" } });
        var request = new { code, name = "指定成员", createUserId = target };
        var (denied, _) = await client.PostGqlRequest(mutation, new { request }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(creator, "User", basic, IdentityPermission.UserPermission.AssignOrgs);
        await client.PostGqlRequest(mutation, new { request });
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<IUser>().Single(x => x.Id == target).OrgCodes.ShouldBe([code]);
    }

    [Fact]
    public async Task EditingUserDoesNotGrantAssignmentOrHiddenAccountAccess()
    {
        var (_, editor, username) = await CreateMember();
        var (role, target, _) = await CreateMember();
        await Authorize(editor, "User", IdentityPermission.UserPermission.Edit);
        using var member = UserClient(username);
        const string edit = "mutation($request: EditUserRequest!) { editUser(request: $request) { id } }";
        await member.PostGqlRequest(edit, new { request = new { id = target, revision = await SuperAdminClient.ReadIdentityRevision("users", target), nickname = "可编辑" } });
        foreach (var request in new object[] {
            new { id = target, revision = await SuperAdminClient.ReadIdentityRevision("users", target), roleIds = Array.Empty<string>() },
            new { id = target, revision = await SuperAdminClient.ReadIdentityRevision("users", target), organizations = Array.Empty<object>() },
            new { id = GeexConstants.SuperAdminId, revision = "hidden", nickname = "不可见" }
        })
        {
            var (rejected, _) = await member.PostGqlRequest(edit, new { request }, ignoreError: true);
            rejected["errors"].ShouldNotBeNull();
        }
        using var read = RootService.CreateScope();
        var row = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Single(x => x.Id == target);
        row.Nickname.ShouldBe("可编辑");
        row.RoleIds.ShouldContain(role);
    }

    [Fact]
    public async Task Preview_does_not_grant_access_and_real_requests_follow_committed_grants()
    {
        var (roleId, userId, username) = await CreateMember();
        using var admin = SuperAdminClient;
        using var member = UserClient(username);
        var permission = AuthorizationPermission.Authorize;
        var input = new { roleId, allowedPermissions = new[] { permission.Value, QueryUsers.Value } };
        var (denied, _) = await member.PostGqlRequest(Preview, input, ignoreError: true);
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(userId, "User", QueryUsers);
        var (data, _) = await admin.PostGqlRequest(Preview, input);
        var change = ReadPreview(data);
        change.Before.Length.ShouldBe(0);
        change.Added.Length.ShouldBe(2);
        change.MemberCount.ShouldBe(1);
        var impact = change.AffectedUsers.Single();
        impact.Id.ShouldBe(userId);
        impact.Username.ShouldBe(username);
        impact.Added.Single().ShouldBe(permission.Value);

        async Task AssertAccess(bool allowed)
        {
            var (me, _) = await member.PostGqlRequest("query { myPermissions }");
            var permissions = me["data"]!["myPermissions"].Deserialize<string[]>().ShouldNotBeNull();
            permissions.Contains(permission.Value).ShouldBe(allowed);
            permissions.Count(x => x == QueryUsers.Value).ShouldBe(1);
            var (actual, _) = await member.PostGqlRequest(Details, new { userId }, ignoreError: !allowed);
            if (!allowed)
            {
                ErrorCode(actual).ShouldBe("AUTH_NOT_AUTHORIZED");
                return;
            }
            var rows = ReadDetails(actual).ToDictionary(x => x.Permission);
            rows[QueryUsers.Value].Granted.ShouldBeTrue();
            rows[QueryUsers.Value].Direct.ShouldBeTrue();
            rows[QueryUsers.Value].Roles.Single().Id.ShouldBe(roleId);
            rows[permission.Value].Granted.ShouldBeTrue();
            rows[permission.Value].Direct.ShouldBeFalse();
            rows[permission.Value].Roles.Single().Name.ShouldBe(username);
            rows[QueryRoles.Value].Granted.ShouldBeFalse();
        }

        await AssertAccess(false);
        await Authorize(roleId, "Role", permission, QueryUsers, QueryUsers);
        await AssertAccess(true);
        var (removal, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        var preview = ReadPreview(removal);
        preview.Before.Length.ShouldBe(2);
        preview.Removed.Length.ShouldBe(2);
        preview.AffectedUsers.Single().Removed.Single().ShouldBe(permission.Value);
        await AssertAccess(true);
        await Authorize(roleId, "Role");
        await AssertAccess(false);
    }

    [Fact]
    public async Task Preview_excludes_members_with_the_same_permission_through_another_role()
    {
        var (roleId, userId, _) = await CreateMember();
        var (other, _, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Id == userId);
        user.AssignRoles(roleId, other);
        await work.SaveChanges();
        await Authorize(roleId, "Role", QueryRoles);
        await Authorize(other, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        var (data, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        var change = ReadPreview(data);
        change.MemberCount.ShouldBe(1);
        change.AffectedUsers.Count.ShouldBe(0);
        var (details, _) = await admin.PostGqlRequest(Details, new { userId });
        var row = ReadDetails(details).Single(x => x.Permission == QueryRoles.Value);
        row.Roles.Count.ShouldBe(2);
        row.Direct.ShouldBeFalse();
    }

    [Fact]
    public async Task User_details_role_preview_and_authorization_respect_tenant_visibility()
    {
        var (roleId, userId, _) = await CreateMember();
        var code = "scope" + ObjectId.GenerateNewId();
        using var admin = SuperAdminClient;
        await admin.PostGqlRequest("mutation($code: String!) { createTenant(request:{code:$code, name:$code}) { id } }", new { code });
        var roleGrants = await admin.ReadRoleGrantRevision(roleId);
        var userGrants = await admin.ReadUserGrantRevision(userId);
        admin.DefaultRequestHeaders.Add("__tenant", code);
        var (details, _) = await admin.PostGqlRequest(Details, new { userId }, ignoreError: true);
        ErrorCode(details).ShouldBe("VALIDATION_ERROR");
        var (preview, _) = await admin.PostGqlRequest(Preview,
            new { roleId, allowedPermissions = Array.Empty<string>() }, ignoreError: true);
        ErrorCode(preview).ShouldBe("VALIDATION_ERROR");

        foreach (var (type, target, permissionRevision) in new[] { ("Role", roleId, roleGrants), ("User", userId, userGrants) })
        {
            var request = new { target, authorizeTargetType = type, permissionRevision, allowedPermissions = new[] { QueryUsers.Value } };
            var (result, _) = await admin.PostGqlRequest("mutation($request: AuthorizeRequest!) { authorize(request:$request) }",
                new { request }, ignoreError: true);
            result["errors"].ShouldNotBeNull();
            ErrorCode(result).ShouldBe("VALIDATION_ERROR");
        }
        ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(userId, QueryUsers).ShouldBeFalse();
    }

    [Fact]
    public async Task New_role_preview_and_super_admin_explanation_use_the_permission_catalog()
    {
        using var admin = SuperAdminClient;
        var (preview, _) = await admin.PostGqlRequest(Preview, new { allowedPermissions = new[] { QueryUsers.Value } });
        var change = ReadPreview(preview);
        change.Added.Single().ShouldBe(QueryUsers.Value);
        change.MemberCount.ShouldBe(0);
        change.AffectedUsers.Count.ShouldBe(0);
        var (details, _) = await admin.PostGqlRequest(Details, new { userId = GeexConstants.SuperAdminId });
        var rows = ReadDetails(details);
        rows.Length.ShouldBeGreaterThan(0);
        rows.All(row => row.SuperAdmin && row.Granted).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Role_permission_writes_follow_the_outer_transaction(bool commit)
    {
        var (role, user, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var collection = work.DbContext.Collection<CasbinRule>();
        Task<long> Policies() => collection.CountDocumentsAsync(x => x.PType == "p" && x.V0 == role);
        enforcer.Enforce(user, QueryUsers).ShouldBeFalse();
        _ = work.StartExplicitTransaction();
        await work.Request(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = work.GetEnforcer().ReadRoleGrants(role).Revision, AllowedPermissions = [QueryUsers]
        });
        await work.SaveChanges();
        var visible = enforcer.Enforce(user, QueryUsers);
        var count = await Policies();
        if (commit) await work.CommitExplicitTransaction();
        else await work.DbContext.AbortTransactionAsync();
        visible.ShouldBeFalse();
        count.ShouldBe(0);
        enforcer.Enforce(user, QueryUsers).ShouldBe(commit);
        (await Policies()).ShouldBe(commit ? 1 : 0);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task HostPermissionSourcesAndPreviewIncludeLegacyHostRecords(bool legacyRole, bool missingField)
    {
        var (roleId, userId, username) = await CreateMember();
        var permission = AuthorizationPermission.Authorize;
        await Authorize(roleId, "Role", permission);
        using var member = UserClient(username);
        using var admin = SuperAdminClient;
        using (var scope = RootService.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
            var updated = legacyRole
                ? await db.Collection<Role>().UpdateOneAsync(x => x.Id == roleId, missingField
                    ? Builders<Role>.Update.Unset(x => x.TenantCode)
                    : Builders<Role>.Update.Set(x => x.TenantCode, (string?)null))
                : await db.Collection<User>().UpdateOneAsync(x => x.Id == userId, missingField
                    ? Builders<User>.Update.Unset(x => x.TenantCode)
                    : Builders<User>.Update.Set(x => x.TenantCode, (string?)null));
            updated.ModifiedCount.ShouldBe(1);
        }

        var (details, _) = await member.PostGqlRequest(Details, new { userId });
        details["errors"].ShouldBeNull();
        var row = ReadDetails(details).Single(x => x.Permission == permission.Value);
        var (result, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        result["errors"].ShouldBeNull();
        var preview = ReadPreview(result);
        await TestExtensions.WriteBusinessEvidence(nameof(HostPermissionSourcesAndPreviewIncludeLegacyHostRecords),
            new { legacyRole, missingField, userId, roleId, row, preview });
        row.Granted.ShouldBeTrue();
        row.Roles.Select(x => x.Id).ShouldBe([roleId]);
        preview.MemberCount.ShouldBe(1);
        var affected = preview.AffectedUsers.Single();
        affected.Id.ShouldBe(userId);
        affected.Removed.ShouldBe([permission.Value]);

        await Authorize(roleId, "Role");
        var (denied, _) = await member.PostGqlRequest(Details, new { userId }, ignoreError: true);
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyRoleChecksAuthorityToWritePermissions(bool existing)
    {
        var (_, actor, name) = await CreateMember();
        var (source, _, fromRoleCode) = await CreateMember();
        var (target, _, code) = await CreateMember();
        var toRoleCode = existing ? code : "new" + ObjectId.GenerateNewId();
        await Authorize(source, "Role", QueryUsers);
        await Authorize(actor, "User", IdentityPermission.RolePermission.Copy);
        using var member = UserClient(name);
        const string mutation = "mutation($request: CopyRoleRequest!) { copyRole(request: $request) { id } }";
        using var admin = SuperAdminClient;
        var reviewed = await ReadRoleTarget(admin, source);
        var args = new { request = new { source = reviewed, toRoleCode, targetPermissionRevision = existing ? await admin.ReadRoleGrantRevision(target) : null } };
        var (blocked, _) = await member.PostGqlRequest(CopyPreview, new { source = reviewed, toRoleCode }, ignoreError: true);
        ErrorCode(blocked).ShouldBe("AUTH_NOT_AUTHORIZED");
        var (response, _) = await member.PostGqlRequest(mutation, args, ignoreError: true);
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().SingleOrDefault(x => x.Code == toRoleCode);
        var inherited = saved != null && ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(saved.Id, QueryUsers);
        inherited.ShouldBeFalse("copyRole without grant authority must not write permissions");
        response["errors"].ShouldNotBeNull();
        (saved?.Id).ShouldBe(existing ? target : null);
        ErrorCode(response).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(actor, "User", IdentityPermission.RolePermission.Copy, AuthorizationPermission.Authorize);
        if (!existing)
        {
            var (cannotCreate, _) = await member.PostGqlRequest(mutation, args, ignoreError: true);
            ErrorCode(cannotCreate).ShouldBe("AUTH_NOT_AUTHORIZED");
            await Authorize(actor, "User", IdentityPermission.RolePermission.Copy, AuthorizationPermission.Authorize,
                IdentityPermission.RolePermission.Create);
        }
        var (allowed, _) = await member.PostGqlRequest(mutation, args);
        var id = allowed["data"]!["copyRole"]!["id"]!.GetValue<string>();
        if (existing) id.ShouldBe(target);
        using var verify = RootService.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Single(x => x.Code == toRoleCode);
        persisted.Id.ShouldBe(id);
        persisted.Name.ShouldBe(existing ? code : fromRoleCode + "_Copy");
        ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(id, QueryUsers).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyRoleRequiresExplicitTargetCode(bool explicitNull)
    {
        var (id, _, code) = await CreateMember();
        var request = new JsonObject { ["source"] = await ReadRoleTarget(SuperAdminClient, id) };
        if (explicitNull) request["toRoleCode"] = null;
        var (response, _) = await SuperAdminClient.PostGqlRequest(
            "mutation($request: CopyRoleRequest!) { copyRole(request: $request) { id } }",
            new { request }, ignoreError: true);
        response["errors"].ShouldNotBeNull();
        (response["data"]?["copyRole"]).ShouldBeNull();
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>()
            .Any(x => x.Code == code + "_Copy").ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveRoleAndPermissionsChecksEachGrantAndCommitsTogether(bool create)
    {
        var (_, actor, name) = await CreateMember();
        var (roleId, _, originalName) = await CreateMember();
        var updated = "changed" + ObjectId.GenerateNewId();
        var basic = create ? IdentityPermission.RolePermission.Create : IdentityPermission.RolePermission.Edit;
        var mutation = create
            ? "mutation($input: CreateRoleRequest!) { save: createRole(request: $input) { id permissions } }"
            : "mutation($input: UpdateRoleRequest!) { save: updateRole(request: $input) { id permissions } }";
        var allowedPermissions = new[] { QueryUsers.Value };
        using var reviewer = SuperAdminClient;
        var variables = new
        {
            input = create
                ? (object)new { roleCode = updated, roleName = updated, allowedPermissions }
                : new { id = roleId, revision = await reviewer.ReadIdentityRevision("roles", roleId), name = updated, permissionRevision = await reviewer.ReadRoleGrantRevision(roleId), allowedPermissions }
        };
        await Authorize(actor, "User", basic);
        using var client = UserClient(name);
        var (denied, _) = await client.PostGqlRequest(mutation, variables, ignoreError: true);
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");
        void VerifyUnchanged()
        {
            using var check = RootService.CreateScope();
            var roles = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>();
            roles.Any(x => x.Name == updated).ShouldBeFalse();
            roles.Single(x => x.Id == roleId).Name.ShouldBe(originalName);
            ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(roleId, QueryUsers).ShouldBeFalse();
        }
        VerifyUnchanged();
        await Authorize(actor, "User", basic, AuthorizationPermission.Authorize);
        var failed = mutation[..mutation.LastIndexOf('}')] + " stop: updateRole(request: { id: \"000000000000000000000000\", revision: \"missing\", name: \"Missing\" }) { id } }";
        using (var admin = SuperAdminClient)
        {
            var (result, _) = await admin.PostGqlRequest(failed, variables, ignoreError: true);
            result["errors"]![0]!["path"]![0]!.GetValue<string>().ShouldBe("stop");
        }
        VerifyUnchanged();

        var (committed, _) = await client.PostGqlRequest(mutation, variables);
        var id = committed["data"]!["save"]!["id"]!.GetValue<string>();
        committed["data"]!["save"]!["permissions"]![0]!.GetValue<string>().ShouldBe(QueryUsers.Value);
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Single(x => x.Name == updated).Id.ShouldBe(id);
        ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(id, QueryUsers).ShouldBeTrue();
    }

    [Fact]
    public async Task MissingRoleGrantsPreservePermissionsAndAnEmptyArrayClearsThem()
    {
        var (id, _, _) = await CreateMember();
        await Authorize(id, "Role", QueryUsers);
        using var client = SuperAdminClient;
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        const string mutation = """
            mutation($request: UpdateRoleRequest!) {
              updateRole(request: $request) { id permissions }
            }
            """;
        await client.PostGqlRequest(mutation, new { request = new { id, revision = await client.ReadIdentityRevision("roles", id), name = "Renamed" } });
        enforcer.Enforce(id, QueryUsers).ShouldBeTrue();
        var (invalid, _) = await client.PostGqlRequest(mutation,
            new { request = new { id, revision = await client.ReadIdentityRevision("roles", id), name = "Invalid", allowedPermissions = (string[]?)null } }, ignoreError: true);
        invalid["errors"].ShouldNotBeNull();
        enforcer.Enforce(id, QueryUsers).ShouldBeTrue();
        var (cleared, _) = await client.PostGqlRequest(mutation, new { request = new { id, revision = await client.ReadIdentityRevision("roles", id), permissionRevision = await client.ReadRoleGrantRevision(id), allowedPermissions = Array.Empty<string>() } });
        cleared["data"]!["updateRole"]!["permissions"]!.AsArray().Count.ShouldBe(0);
        enforcer.Enforce(id, QueryUsers).ShouldBeFalse();
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Single(x => x.Id == id).Name.ShouldBe("Renamed");
    }

    [Fact]
    public async Task CopyRoleResolvesTheTargetInTheCurrentTenant()
    {
        var (sourceId, _, _) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        var tenant = "tenant" + ObjectId.GenerateNewId();
        var toRoleCode = "target" + ObjectId.GenerateNewId();
        string foreignId;
        using (var scope = RootService.CreateScope())
        {
            using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            foreignId = work.Create(new CreateRoleRequest { RoleCode = toRoleCode, RoleName = toRoleCode }).Id;
            await work.SaveChanges();
        }
        await AuthorizeInTenant(tenant, foreignId, "Role", QueryRoles);

        using var admin = SuperAdminClient;
        var (response, _) = await admin.PostGqlRequest("""
            mutation($request: CopyRoleRequest!) { copyRole(request: $request) { id code } }
            """, new { request = new { source = await ReadRoleTarget(admin, sourceId), toRoleCode } });
        response["errors"].ShouldBeNull();
        var copiedId = response["data"]!["copyRole"]!["id"]!.GetValue<string>();
        using var read = RootService.CreateScope();
        var reader = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var roles = reader.Query<IRole>().Where(x => x.Code == toRoleCode && x.Id == copiedId).ToList();
        roles.Single(x => x.Id == copiedId).Id.ShouldBe(copiedId);
        using (read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
            roles.Add(reader.Query<IRole>().Single(x => x.Code == toRoleCode));
        await TestExtensions.WriteBusinessEvidence(nameof(CopyRoleResolvesTheTargetInTheCurrentTenant),
            new { sourceId, foreignId, copiedId, roles = roles.Select(x => new { x.Id, x.TenantCode, x.Permissions }) });
        copiedId.ShouldNotBe(foreignId);
        roles.Single(x => x.Id == foreignId).Permissions.ShouldBe([QueryRoles.Value]);
        var copy = roles.Single(x => x.Id == copiedId);
        copy.TenantCode.ShouldBeNullOrEmpty();
        copy.Permissions.ShouldBe([QueryUsers.Value]);
    }

    [Fact]
    public async Task WildcardPreviewMatchesTheRegisteredPermissionsLostAfterSave()
    {
        var (roleId, userId, username) = await CreateMember();
        await Authorize(userId, "User", QueryRoles);
        using var scope = RootService.CreateScope();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        const string policy = "identity_query_*";
        enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = roleId, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = enforcer.ReadRoleGrants(roleId).Revision, AllowedPermissions = [new AppPermission(policy)]
        });
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChanges();
        using var admin = SuperAdminClient;
        using var member = UserClient(username);

        async Task<string[]> CurrentKeys()
        {
            var (result, _) = await member.PostGqlRequest("query { myPermissions }");
            return result["data"]!["myPermissions"].Deserialize<string[]>().ShouldNotBeNull();
        }

        var current = await CurrentKeys();
        var (data, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        var preview = ReadPreview(data);
        enforcer.Enforce(userId, QueryUsers).ShouldBeTrue();
        await Authorize(roleId, "Role");
        var remaining = await CurrentKeys();
        await TestExtensions.WriteBusinessEvidence(nameof(WildcardPreviewMatchesTheRegisteredPermissionsLostAfterSave),
            new { roleId, userId, current, preview, remaining });

        enforcer.Enforce(userId, QueryUsers).ShouldBeFalse();
        enforcer.Enforce(userId, QueryRoles).ShouldBeTrue();
        var affected = preview.AffectedUsers.Single();
        affected.Id.ShouldBe(userId);
        affected.Removed.ShouldContain(QueryUsers.Value);
        affected.Removed.ShouldNotContain(QueryRoles.Value);
        preview.Before.ShouldContain(QueryUsers.Value);
        preview.Before.ShouldNotContain(policy);
        current.ShouldContain(QueryUsers.Value);
        current.ShouldNotContain(policy);
        affected.Removed.Order().ShouldBe(current.Except(remaining).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdatingThenCopyingInOneMutationReturnsAndPersistsTheSamePermissions(bool existing)
    {
        var (sourceId, _, _) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        var targetCode = existing ? (await CreateMember()).username : "copy_" + ObjectId.GenerateNewId();
        using var admin = SuperAdminClient;
        var source = await ReadRoleTarget(admin, sourceId);
        var preview = await ReadCopyPreview(admin, source, targetCode);
        var (result, _) = await admin.PostGqlRequest("""
            mutation($update: UpdateRoleRequest!, $copy: CopyRoleRequest!) {
                updateRole(request: $update) { id permissions }
                copyRole(request: $copy) { id permissions }
            }
            """, new
        {
            update = new { id = sourceId, revision = await admin.ReadIdentityRevision("roles", sourceId), permissionRevision = await admin.ReadRoleGrantRevision(sourceId), allowedPermissions = new[] { QueryRoles.Value } },
            copy = new { source, toRoleCode = targetCode, targetPermissionRevision = preview.Permissions.PermissionRevision }
        });

        var data = result["data"]!;
        data["updateRole"]!["permissions"].Deserialize<string[]>().ShouldBe([QueryRoles.Value]);
        data["copyRole"]!["permissions"].Deserialize<string[]>().ShouldBe([QueryRoles.Value]);
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var target = work.Query<IRole>().Single(role => role.Code == targetCode);
        target.Id.ShouldBe(data["copyRole"]!["id"]!.GetValue<string>());
        target.Permissions.ShouldBe([QueryRoles.Value]);
        work.GetEnforcer().GetPermissions(sourceId).ShouldBe([QueryRoles.Value]);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task CopyUsesLatestRolePermissionsInTheSameUnitOfWork(bool clear, bool saveBeforeCopy, bool commit)
    {
        var (sourceId, sourceUser, _) = await CreateMember();
        var (targetId, targetUser, targetCode) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        var originalTarget = IdentityPermission.RolePermission.Create;
        await Authorize(targetId, "Role", originalTarget);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        using var admin = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        string[] expected = clear ? [] : [QueryRoles.Value];

        await using (work.StartExplicitTransaction())
        {
            var source = work.Query<Role>().Single(r => r.Id == sourceId);
            source.UpdateRole(new UpdateRoleRequest
            {
                Id = sourceId, Revision = source.Revision, PermissionRevision = work.GetEnforcer().ReadRoleGrants(sourceId).Revision, AllowedPermissions = clear ? new List<AppPermission>() : new List<AppPermission> { QueryRoles }
            });
            if (saveBeforeCopy) await work.SaveChanges();
            var target = await work.Request(ReviewedCopy(work, sourceId, targetId, targetCode));
            source.Permissions.ShouldBe(expected);
            target.Permissions.ShouldBe(expected);
            await work.SaveChanges();
            enforcer.Enforce(sourceUser, QueryUsers).ShouldBeTrue();
            enforcer.Enforce(targetUser, originalTarget).ShouldBeTrue();
            enforcer.Enforce(targetUser, QueryRoles).ShouldBeFalse();
            enforcer.Enforce(targetUser, QueryUsers).ShouldBeFalse();
            if (commit) await work.CommitExplicitTransaction();
        }

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var sourceGrants = saved.Query<Role>().Single(r => r.Id == sourceId).Permissions;
        var targetGrants = saved.Query<Role>().Single(r => r.Id == targetId).Permissions;
        await TestExtensions.WriteBusinessEvidence(nameof(CopyUsesLatestRolePermissionsInTheSameUnitOfWork),
            new { clear, saveBeforeCopy, commit, sourceId, targetId, sourceGrants, targetGrants });
        sourceGrants.ShouldBe(commit ? expected : new[] { QueryUsers.Value });
        targetGrants.ShouldBe(commit ? expected : new[] { originalTarget.Value });
        var committed = saved.GetEnforcer();
        committed.Enforce(sourceUser, QueryUsers).ShouldBe(!commit);
        committed.Enforce(targetUser, originalTarget).ShouldBe(!commit);
        committed.Enforce(targetUser, QueryRoles).ShouldBe(commit && !clear);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyRoleKeepsStoredWildcardOutOfPermissionCatalog(bool saveSource)
    {
        var (sourceId, _, _) = await CreateMember();
        var (targetId, userId, targetCode) = await CreateMember();
        using var scope = RootService.CreateScope();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        const string policy = "identity_query_*";
        enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = sourceId, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = enforcer.ReadRoleGrants(sourceId).Revision, AllowedPermissions = [new AppPermission(policy)]
        });
        if (saveSource) await work.SaveChanges();
        AppPermission.DynamicValues.Any(x => x.Value == policy).ShouldBeFalse();

        using var admin = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        await work.Request(ReviewedCopy(work, sourceId, targetId, targetCode));
        await work.SaveChanges();
        var rules = await work.DbContext.Collection<CasbinRule>().Find(r => r.V0 == targetId && r.PType == "p").ToListAsync();
        var copied = rules.Select(rule => $"{rule.V1}_{rule.V2}_{rule.V3}").ToArray();
        var catalogued = AppPermission.DynamicValues.Any(x => x.Value == policy);
        await TestExtensions.WriteBusinessEvidence(nameof(CopyRoleKeepsStoredWildcardOutOfPermissionCatalog),
            new { sourceId, targetId, userId, policy, copied, catalogued });
        copied.ShouldBe([policy]);
        enforcer.Enforce(userId, QueryUsers).ShouldBeTrue();
        catalogued.ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopiedPermissionsFollowTheOuterTransaction(bool commit)
    {
        var (sourceId, _, _) = await CreateMember();
        var (targetId, userId, targetCode) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        await Authorize(targetId, "Role", QueryRoles);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var rules = work.DbContext.Collection<CasbinRule>();
        Task<List<string>> PersistedFields() => rules.Find(x => x.PType == "p" && x.V0 == targetId)
            .Project(x => x.V3).ToListAsync();
        _ = work.StartExplicitTransaction();
        using var admin = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var copied = await work.Request(ReviewedCopy(work, sourceId, targetId, targetCode));
        await work.SaveChanges();
        var before = await PersistedFields();
        var visible = enforcer.Enforce(userId, QueryUsers);
        if (commit) await work.CommitExplicitTransaction();
        else await work.DbContext.AbortTransactionAsync();
        var after = await PersistedFields();
        await TestExtensions.WriteBusinessEvidence(nameof(CopiedPermissionsFollowTheOuterTransaction),
            new { commit, sourceId, targetId, userId, before, visible, after });
        copied.Id.ShouldBe(targetId);
        before.ShouldBe([QueryRoles.Field]);
        visible.ShouldBeFalse();
        after.ShouldBe([commit ? QueryUsers.Field : QueryRoles.Field]);
        enforcer.Enforce(userId, QueryUsers).ShouldBe(commit);
        enforcer.Enforce(userId, QueryRoles).ShouldBe(!commit);
    }
}
