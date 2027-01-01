using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Geex.Extensions.Identity.Gql;
using Geex.Tests.FeatureTests.TestEntities;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityTenantRelationsTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData(".child", false)]
    [InlineData(".missing.child", false)]
    [InlineData(".missing.child", true)]
    public async Task PendingChildCannotOutliveItsDeletedParent(string suffix, bool recode)
    {
        var code = Code();
        using var seed = RootService.CreateScope();
        var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = setup.Attach(new Org(code, "原组织"));
        var source = recode ? setup.Attach(new Org(Code(), "待改码组织")) : null;
        await setup.SaveChanges();
        using var adding = RootService.CreateScope();
        var pending = adding.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (source == null)
            await pending.Request(CreateOrgRequest.New(code + suffix, "下级组织", OrgTypeEnum.Default));
        else
            pending.Query<Org>().Single(x => x.Id == source.Id).SetCode(code + suffix);

        using var deleting = RootService.CreateScope();
        var work = deleting.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.Request(new DeleteOrgRequest([new(root.Id, root.Revision)], [root.Id]));
        await work.SaveChanges();

        await Should.ThrowAsync<global::MongoDB.Entities.Exceptions.RevisionConflictException>(() => pending.SaveChanges());
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>()
            .Any(x => x.Id == root.Id || x.Code == code + suffix).ShouldBeFalse();
        if (source != null) read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>()
            .Single(x => x.Id == source.Id).Code.ShouldBe(source.Code);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("recode")]
    [InlineData("move")]
    public async Task UntrackedOrganizationCannotChangeTheTrackedTree(string operation)
    {
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var org = setup.Attach(new Org(Code(), "原组织"));
        var child = setup.Attach(new Org(org.Code + ".leaf", "下级"));
        var parent = setup.Attach(new Org(Code(), "父级"));
        await setup.SaveChanges();

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var copy = work.Query<Org>().AsNoTracking().Single(x => x.Id == org.Id);
        var failure = Record.Exception(() =>
        {
            switch (operation)
            {
                case "update":
                    copy.UpdateOrg(UpdateOrgRequest.New(org.Id, org.Revision, name: "改名", code: Code()));
                    break;
                case "recode":
                    copy.SetCode(Code());
                    break;
                case "move":
                    copy.MoveToParent(new(org.Id, org.Revision, new OrganizationReference(parent.Id, parent.Code)));
                    break;
            }
        });
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var orgs = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>();
        foreach (var expected in new[] { org, child, parent })
        {
            var saved = orgs.Single(x => x.Id == expected.Id);
            saved.Code.ShouldBe(expected.Code);
            saved.Revision.ShouldBe(expected.Revision);
        }
        Assert.IsType<InvalidOperationException>(failure);
    }

    [Fact]
    public async Task MoveOrgRequiresAnExplicitDestinationAndTheReviewedVersion()
    {
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var leaf = setup.Attach(new Org(Code(), "待移动"));
        var parent = setup.Attach(new Org(Code(), "父级"));
        await setup.SaveChanges();
        var originalCode = leaf.Code;
        var request = new { id = leaf.Id, revision = leaf.Revision, newParent = new { id = parent.Id, code = parent.Code } };
        const string move = "mutation($request: MoveOrgRequest!) { moveOrg(request: $request) }";
        using var client = SuperAdminClient;
        var (moved, _) = await client.PostGqlRequest(move, new { request });
        moved["data"]!["moveOrg"]!.GetValue<bool>().ShouldBeTrue();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Single(x => x.Id == leaf.Id);
        saved.Code.ShouldBe(parent.Code + "." + originalCode);
        saved.Revision.ShouldNotBe(leaf.Revision);
        var (stale, _) = await client.PostGqlRequest(move, new { request }, ignoreError: true);
        ((string?)stale["errors"]![0]!["extensions"]!["reason"]).ShouldBe("RevisionChanged");
        var (missing, _) = await client.PostGqlRequest(move, new { request = new { id = saved.Id, revision = saved.Revision } }, ignoreError: true);
        ((string?)missing["errors"]![0]!["extensions"]!["code"]).ShouldBe("VALIDATION_ERROR");
        var (wrong, _) = await client.PostGqlRequest(move,
            new { request = new { id = saved.Id, revision = saved.Revision, newParent = new { id = leaf.Id, code = parent.Code } } }, ignoreError: true);
        ((string?)wrong["errors"]![0]!["extensions"]!["reason"]).ShouldBe("SelectionChanged");

        var (root, _) = await client.PostGqlRequest($$"""
            mutation { moveOrg(request: { id: "{{saved.Id}}", revision: "{{saved.Revision}}", newParent: null }) }
            """);
        root["data"]!["moveOrg"]!.GetValue<bool>().ShouldBeTrue();
        using var verify = RootService.CreateScope();
        var current = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Single(x => x.Id == leaf.Id);
        current.Code.ShouldBe(originalCode);
        current.Revision.ShouldNotBe(saved.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveRejectsChangedSourceOrReusedParentCode(bool replaceParent)
    {
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var root = setup.Attach(new Org(Code(), "待移动"));
        var child = setup.Attach(new Org(root.Code + ".leaf", "下级"));
        var parent = setup.Attach(new Org(Code(), "目标"));
        await setup.SaveChanges();
        var request = new MoveOrgRequest(root.Id, root.Revision, new OrganizationReference(parent.Id, parent.Code));

        using (var competing = RootService.CreateScope())
        {
            var writer = competing.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var changed = writer.Query<Org>().Single(x => x.Id == (replaceParent ? parent.Id : root.Id));
            if (replaceParent)
            {
                changed.SetCode(Code());
                await writer.SaveChanges();
                writer.Attach(new Org(parent.Code, "同码新组织"));
            }
            else changed.UpdateOrg(UpdateOrgRequest.New(changed.Id, changed.Revision, name: "已修改"));
            await writer.SaveChanges();
        }

        using var saving = RootService.CreateScope();
        var work = saving.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var failure = await Record.ExceptionAsync(() => work.Request(request));
        await work.SaveChanges();

        using var verify = RootService.CreateScope();
        var orgs = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>();
        orgs.Single(x => x.Id == root.Id).Code.ShouldBe(root.Code);
        orgs.Single(x => x.Id == child.Id).Code.ShouldBe(child.Code);
        Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(replaceParent
            ? WriteConflictReason.SelectionChanged : WriteConflictReason.RevisionChanged);
    }

    [Theory]
    [InlineData("repeat")]
    [InlineData("include")]
    [InlineData("exclude")]
    [InlineData("edit")]
    [InlineData("assign")]
    [InlineData("restore")]
    [InlineData("extend")]
    [InlineData("rejected")]
    public async Task OnlyNewMembershipsClaimTheSelectedOrganization(string action)
    {
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var original = setup.Attach(new Org(Code(), "初始组织"));
        var extra = setup.Attach(new Org(Code(), "另一组织"));
        var selected = new OrganizationReference(original.Id, original.Code);
        var user = setup.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Local-test-1".ToMd5(), Organizations = [selected]
        });
        await setup.SaveChanges();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = work.Query<User>().Single(x => x.Id == user.Id);
        var another = new OrganizationReference(extra.Id, extra.Code);
        switch (action)
        {
            case "repeat":
                member.AssignOrgs(original.Code, original.Code);
                break;
            case "include":
            case "exclude":
                await work.Request(new ChangeOrganizationMembersRequest
                {
                    Organization = action == "include" ? selected : another,
                    UserIds = [user.Id], Add = action == "include"
                });
                break;
            case "edit":
                await member.EditAsync(new EditUserRequest
                {
                    Id = user.Id, Revision = user.Revision, Organizations = new List<OrganizationReference> { selected }
                });
                break;
            case "assign":
                await work.Request(new AssignOrgRequest
                {
                    UserOrgsMap = [new() { UserId = user.Id, Revision = user.Revision, Organizations = [selected] }]
                });
                break;
            case "restore":
                member.AssignOrgs(original.Code, extra.Code);
                member.AssignOrgs(original.Code);
                break;
            case "extend":
                member.AssignOrgs(original.Code, extra.Code);
                break;
            case "rejected":
                await Should.ThrowAsync<BusinessException>(() => member.EditAsync(new EditUserRequest
                {
                    Id = user.Id, Revision = user.Revision,
                    Organizations = new List<OrganizationReference> { another }, RoleIds = new List<string> { Code() }
                }));
                break;
        }
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var orgs = saved.Query<Org>();
        orgs.Single(x => x.Id == original.Id).Revision.ShouldBe(original.Revision);
        var extraRevision = orgs.Single(x => x.Id == extra.Id).Revision;
        var current = saved.Query<IUser>().Single(x => x.Id == user.Id);
        if (action == "extend")
        {
            extraRevision.ShouldNotBe(extra.Revision);
            current.OrgCodes.ShouldBe([original.Code, extra.Code]);
        }
        else
        {
            extraRevision.ShouldBe(extra.Revision);
            current.OrgCodes.ShouldBe([original.Code]);
            current.Revision.ShouldBe(user.Revision);
        }
    }

    [Theory]
    [InlineData("detach")]
    [InlineData("reload")]
    [InlineData("recode")]
    [InlineData("changed")]
    [InlineData("tenant")]
    public async Task AddedMembershipRequiresTheOrganizationSelectedInThisUnitOfWork(string action)
    {
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var org = setup.Attach(new Org(Code(), "原组织"));
        var user = setup.Create(new CreateUserRequest { Username = Code(), Password = "Local-test-1".ToMd5() });
        await setup.SaveChanges();

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = work.Query<User>().Single(x => x.Id == user.Id);
        member.AssignOrgs(org.Code);
        var selected = work.Query<Org>().Single(x => x.Id == org.Id);
        if (action == "tenant") selected.TenantCode = Code();
        else work.DbContext.Detach(selected);
        if (action == "recode") org.SetCode(Code());
        if (action == "changed") org.MarkRevisionChanged();
        if (action is "changed" or "recode") await setup.SaveChanges();
        if (action is "reload" or "changed" or "recode")
            work.Query<Org>().Single(x => x.Id == org.Id).Revision.ShouldBe(org.Revision);
        var failure = await Record.ExceptionAsync(async () => { await work.SaveChanges(); });

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<User>().Single(x => x.Id == user.Id);
        var persisted = check.Query<Org>().Single(x => x.Id == org.Id);
        if (action == "reload")
        {
            failure.ShouldBeNull();
            saved.OrgCodes.ShouldBe([org.Code]);
            persisted.Revision.ShouldNotBe(org.Revision);
        }
        else
        {
            saved.OrgCodes.ShouldBeEmpty();
            persisted.Revision.ShouldBe(org.Revision);
            Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(action == "changed"
                ? WriteConflictReason.RevisionChanged : WriteConflictReason.SelectionChanged);
        }
    }

    [Fact]
    public async Task PendingMembershipCannotFollowAReusedOrganizationCode()
    {
        var oldCode = Code();
        var newCode = Code();
        using var seed = RootService.CreateScope();
        var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = setup.Attach(new Org(oldCode, "旧组织"));
        var member = setup.Create(new CreateUserRequest { Username = Code(), Password = "Password123!".ToMd5() });
        await setup.SaveChanges();

        using var adding = RootService.CreateScope();
        var pending = adding.ServiceProvider.GetRequiredService<IUnitOfWork>();
        pending.Query<User>().Single(user => user.Id == member.Id).AssignOrgs([oldCode]);
        using var moving = RootService.CreateScope();
        var move = moving.ServiceProvider.GetRequiredService<IUnitOfWork>();
        move.Query<Org>().Single(x => x.Id == org.Id).SetCode(newCode);
        await move.SaveChanges();
        move.Attach(new Org(oldCode, "新组织"));
        await move.SaveChanges();

        await Should.ThrowAsync<global::MongoDB.Entities.Exceptions.RevisionConflictException>(() => pending.SaveChanges());
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<User>().Single(user => user.Id == member.Id).OrgCodes.ShouldBeEmpty();
        saved.Query<Org>().Single(x => x.Id == org.Id).Code.ShouldBe(newCode);
        saved.Query<Org>().Single(x => x.Code == oldCode).Id.ShouldNotBe(org.Id);
    }

    [Theory]
    [InlineData(null, "root")]
    [InlineData("headquarters", "headquarters")]
    [InlineData("root", "root")]
    public async Task SuperAdministratorRepairsOnlyTheCurrentTenantAndCreatesMissingRoot(string? existingCode, string expected)
    {
        var code = Code();
        string userId;
        using (var seed = RootService.CreateScope())
        using (seed.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code))
        {
            var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (existingCode != null)
            {
                setup.Attach(new Org(existingCode, "已有总部"));
                setup.Attach(new Org(existingCode + ".sales", "销售"));
            }
            if (existingCode == "root") setup.Attach(new Org(code, "分公司"));
            var member = setup.Create(new CreateUserRequest { Username = Code(), Password = "Password123!".ToMd5() });
            userId = member.Id;
            await setup.SaveChanges();
        }

        async Task Repair(string? tenant, string id)
        {
            using var scope = RootService.CreateScope();
            using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            using var login = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(id);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new FixUserOrgRequest());
            await work.SaveChanges();
        }

        var denied = await Should.ThrowAsync<BusinessException>(() => Repair(code, userId));
        denied.ExceptionCode.ShouldBe(GeexExceptionType.Forbidden.Value);
        await Repair(Code(), GeexConstants.SuperAdminId);
        using (var check = RootService.CreateScope())
        using (check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code))
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == userId).OrgCodes.ShouldBeEmpty();
        await Repair(code, GeexConstants.SuperAdminId);
        await Repair(code, GeexConstants.SuperAdminId);
        using var read = RootService.CreateScope();
        using var current = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<User>().Single(x => x.Id == userId).OrgCodes.ShouldBe([expected]);
        var orgs = saved.Query<Org>().Where(x => x.TenantCode == code).ToList();
        orgs.Single(x => x.Code == expected).Name.ShouldBe(existingCode == null ? "公司总部" : "已有总部");
        orgs.Count.ShouldBe(existingCode switch { null => 1, "root" => 3, _ => 2 });
    }

    [Fact]
    public async Task RepairRejectsAmbiguousHeadquartersWithoutChangingMembership()
    {
        var tenant = Code();
        using var seed = RootService.CreateScope();
        using var current = seed.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var a = setup.Attach(new Org("a", "集团总部"));
        setup.Attach(new Org("b", "其他"));
        var member = setup.Create(new CreateUserRequest { Username = Code(), Password = "Local-test-1" });
        await setup.SaveChanges();
        try
        {
            using var scope = RootService.CreateScope();
            using var target = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            using var admin = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var error = await Should.ThrowAsync<BusinessException>(() => work.Request(new FixUserOrgRequest()));
            error.ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
            work.Query<User>().Single(x => x.Id == member.Id).OrgCodes.ShouldBeEmpty();
        }
        finally
        {
            member.AssignOrgs(a.Code);
            await setup.SaveChanges();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneOrganizationDeletionChecksBusinessRulesAndRejectsTheWholeBatch(bool blocked)
    {
        var code = Code();
        using var seed = RootService.CreateScope();
        var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var empty = setup.Attach(new Org(code, "空组织"));
        var second = setup.Attach(new Org(code + "B", "其他组织"));
        if (blocked) setup.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(second.Id, second.Code)]
        });
        await setup.SaveChanges();
        var ids = new[] { empty.Id, second.Id };
        int Count()
        {
            using var check = RootService.CreateScope();
            return check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Count(x => ids.Contains(x.Id));
        }

        using var edit = RootService.CreateScope();
        var work = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = false;
        var mutation = new OrgMutation(work);
        if (blocked)
            await Should.ThrowAsync<BusinessException>(() => mutation.DeleteOrg([new(empty.Id, empty.Revision), new(second.Id, second.Revision)], ids));
        else
            await Should.ThrowAsync<InvalidOperationException>(() => mutation.DeleteOrg([new(empty.Id, empty.Revision), new(second.Id, second.Revision)], ids));
        Count().ShouldBe(2);
        await work.SaveChanges();
        Count().ShouldBe(2);
    }

    private sealed record Member(string Id, string RootId, string ChildId, string RoleId, string ExtraId, string ExtraCode, string? Tenant);
    private static string Code() => $"t{Guid.NewGuid():N}";

    private static Task SeedLegacyOrg(IUnitOfWork work, string code) =>
        work.DbContext.Collection<Org>().InsertOneAsync(new Org(code, "历史编码") { Id = ObjectId.GenerateNewId().ToString() });

    private async Task<Member> Seed(string code, string? tenant)
    {
        using var scope = ScopedService.CreateScope();
        using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = new Org(code, "总部");
        var child = new Org(code + ".leaf", "分部");
        var extra = new Org(Code(), "独有组织");
        var role = new Role(Code());
        uow.Attach(root);
        uow.Attach(child);
        uow.Attach(extra);
        uow.Attach(role);
        var user = uow.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(root.Id, code), new(child.Id, child.Code)], RoleIds = [role.Id]
        });
        await uow.SaveChanges();
        return new Member(user.Id, root.Id, child.Id, role.Id, extra.Id, extra.Code, tenant);
    }

    private void Verify(Member member, params string[] codes)
    {
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(member.Tenant);
        var saved = uow.Query<IUser>().Single(x => x.Id == member.Id);
        saved.OrgCodes.ShouldBe(codes);
        saved.RoleIds.ShouldBe([member.RoleId]);
    }

    [Fact]
    public async Task LegacyAssignOrgsAcceptsOrgCodesWithoutRevision()
    {
        var member = await Seed(Code(), Code());
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", member.Tenant);
        var (result, _) = await client.PostGqlRequest(
            "mutation($request: AssignOrgRequest!) { assignOrgs(request: $request) }",
            new { request = new { userOrgsMap = new[] { new { userId = member.Id, orgCodes = new[] { member.ExtraCode } } } } });
        result["errors"].ShouldBeNull();
        result["data"]!["assignOrgs"]!.GetValue<bool>().ShouldBeTrue();
        Verify(member, member.ExtraCode);
    }

    [Fact]
    public async Task LegacyEditUserAcceptsOrgCodes()
    {
        var member = await Seed(Code(), Code());
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", member.Tenant);
        var (result, _) = await client.PostGqlRequest(
            "mutation($request: EditUserRequest!) { editUser(request: $request) { id } }",
            new { request = new { id = member.Id, orgCodes = new[] { member.ExtraCode } } });
        result["errors"].ShouldBeNull();
        Verify(member, member.ExtraCode);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("pending")]
    [InlineData("self")]
    [InlineData("descendant")]
    [InlineData("missingParent")]
    [InlineData("subtree")]
    [InlineData("moveCollision")]
    [InlineData("ambiguousRoot")]
    [InlineData("ambiguousChild")]
    [InlineData("ambiguousParent")]
    public async Task InvalidOrganizationChangeKeepsTheWholeTree(string kind)
    {
        var code = Code();
        var other = Code();
        var member = await Seed(code, null);
        using (var seed = ScopedService.CreateScope())
        {
            var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Attach(new Org(other, "目标"));
            var occupied = kind switch
            {
                "ambiguousRoot" => code,
                "ambiguousChild" => code + ".leaf",
                "ambiguousParent" => other,
                "subtree" => other + ".new.leaf",
                "moveCollision" => other + "." + code + ".leaf",
                _ => null
            };
            await work.SaveChanges();
            if (occupied != null)
                await SeedLegacyOrg(work, occupied);
        }

        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = uow.Query<Org>().Single(x => x.Id == member.RootId);
        var child = uow.Query<Org>().Single(x => x.Id == member.ChildId);
        var pending = Code();
        if (kind == "pending") await uow.Request(CreateOrgRequest.New(pending, "初次创建", OrgTypeEnum.Default));

        await Should.ThrowAsync<BusinessException>(async () =>
        {
            switch (kind)
            {
                case "pending":
                case "create":
                    await uow.Request(CreateOrgRequest.New(kind == "pending" ? pending : code, "重复", OrgTypeEnum.Default));
                    break;
                case "ambiguousRoot":
                case "ambiguousChild":
                case "subtree":
                    await uow.Request(UpdateOrgRequest.New(root.Id, root.Revision, "无效改名", other + ".new"));
                    break;
                default:
                    var parent = kind switch
                    {
                        "self" => code,
                        "descendant" => child.Code,
                        "missingParent" => Code(),
                        _ => other
                    };
                    var parentId = uow.Query<Org>().FirstOrDefault(x => x.Code == parent)?.Id ?? ObjectId.GenerateNewId().ToString();
                    await uow.Request(new MoveOrgRequest(root.Id, root.Revision, new OrganizationReference(parentId, parent)));
                    break;
            }
        });
        root.Code.ShouldBe(code);
        root.Name.ShouldBe("总部");
        child.Code.ShouldBe(code + ".leaf");
        Verify(member, code, code + ".leaf");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentOrgCreationAndMoveCannotOverwriteOccupiedCodes(bool move)
    {
        var source = Code();
        var next = Code();
        var target = move ? next + "." + source + ".leaf" : next;
        var sourceChild = source + ".leaf";
        using var setup = RootService.CreateScope();
        var initial = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = initial.Attach(new Org(source, source));
        var leaf = initial.Attach(new Org(sourceChild, sourceChild));
        var destination = move ? initial.Attach(new Org(next, next)) : null;
        await initial.SaveChanges();

        using var firstScope = RootService.CreateScope();
        using var secondScope = RootService.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var second = secondScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var occupied = await first.Request(CreateOrgRequest.New(target, "先提交", OrgTypeEnum.Default));
        if (move) await second.Request(new MoveOrgRequest(root.Id, root.Revision, new OrganizationReference(destination!.Id, next)));
        else await second.Request(CreateOrgRequest.New(target, "后提交", OrgTypeEnum.Default));
        second.PreSaveChanges += () => first.SaveChanges();
        var conflict = await Record.ExceptionAsync(() => second.SaveChanges());
        (conflict is global::MongoDB.Entities.Exceptions.RevisionConflictException
            or MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
            or MongoCommandException { Code: 112 }).ShouldBeTrue();
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        var error = handler.Handle(handler.CreateUnexpectedError(conflict).Build());
        error.Code.ShouldBe(GeexExceptionType.Conflict.Value);
        error.Message.ShouldContain("刷新");

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>();
        saved.Single(o => o.Code == target).Id.ShouldBe(occupied.Id);
        saved.Single(o => o.Id == root.Id).Code.ShouldBe(source);
        saved.Single(o => o.Id == leaf.Id).Code.ShouldBe(sourceChild);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingBothAncestorAndDescendantOnlyVisitsTheSubtreeOnce(bool parentFirst)
    {
        var code = Code();
        using var scope = RootService.CreateScope();
        var setup = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = setup.Attach(new Org(code, "父节点"));
        var child = setup.Attach(new Org(code + ".1", "子节点"));
        var neighbor = setup.Attach(new Org(code + "1", "相邻组织"));
        var grandchild = setup.Attach(new Org(code + ".1.2", "未选中的孙节点"));
        var legacy = setup.Attach(new Org(code + ".missing.3", "缺少中间层的历史组织"));
        await setup.SaveChanges();

        string[] ids = parentFirst ? [root.Id, child.Id] : [child.Id, root.Id];
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest(PreviewDeletion, new { ids });
        var expectedIds = preview["data"]!["orgDeletionScope"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray();
        expectedIds.ShouldBe([root.Id, child.Id, grandchild.Id, legacy.Id], ignoreOrder: true);
        var (result, _) = await client.PostGqlRequest(DeleteConfirmed, new { targets = ids.Select(id => new { id, revision = id == root.Id ? root.Revision : child.Revision }), expectedIds });
        result["data"]!["deleteOrg"]!.GetValue<bool>().ShouldBeTrue();
        using var read = RootService.CreateScope();
        var remaining = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>();
        remaining.Single(o => o.Code.StartsWith(code)).Id.ShouldBe(neighbor.Id);
    }

    private const string PreviewDeletion = "query($ids: [String!]!) { orgDeletionScope(ids: $ids) }";
    private const string DeleteConfirmed = """
        mutation($targets: [RevisionTargetInput!]!, $expectedIds: [String!]!) {
          deleteOrg(targets: $targets, expectedIds: $expectedIds)
        }
        """;

    [Fact]
    public async Task RenamingAnOrganizationDeletedSinceReviewReturnsNotFound()
    {
        using var seed = RootService.CreateScope();
        var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = work.Attach(new Org(Code(), "原组织"));
        await work.SaveChanges();

        using var client = SuperAdminClient;
        var id = org.Id;
        var revision = await client.ReadIdentityRevision("orgs", id);
        var (deleted, _) = await client.PostGqlRequest(DeleteConfirmed,
            new { targets = new[] { new { id, revision } }, expectedIds = new[] { id } });
        deleted["data"]!["deleteOrg"]!.GetValue<bool>().ShouldBeTrue();

        using var response = await client.PostAsJsonAsync(GqlEndpoint, new
        {
            query = "mutation($request: UpdateOrgRequest!) { updateOrg(request: $request) { id } }",
            variables = new { request = new { id, revision, name = "改名" } }
        });
        var result = await response.Content.ReadFromJsonAsync<JsonNode>();
        var error = result!["errors"]!.AsArray().Single()!;
        error["path"]![0]!.GetValue<string>().ShouldBe("updateOrg");
        error["extensions"]!["code"]!.GetValue<string>().ShouldBe(GeexExceptionType.NotFound.Value);
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == id).ShouldBeFalse();
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("grow")]
    [InlineData("shrink")]
    [InlineData("replace")]
    public async Task DeletionRejectsAChangedSubtreeEvenWhenItsSizeIsUnchanged(string change)
    {
        var code = Code();
        using var seed = RootService.CreateScope();
        var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = setup.Attach(new Org(code, "选中的组织"));
        var child = setup.Attach(new Org(code + ".1", "下级组织"));
        await setup.SaveChanges();
        string[] ids = [root.Id];
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest(PreviewDeletion, new { ids });
        var expectedIds = preview["data"]!["orgDeletionScope"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray();
        expectedIds.ShouldBe([root.Id, child.Id], ignoreOrder: true);

        using var edit = RootService.CreateScope();
        var work = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var survivors = new List<string> { root.Id, child.Id };
        if (change != "grow") work.Query<Org>().Single(org => org.Id == child.Id).SetCode(Code());
        if (change != "shrink") survivors.Add(work.Attach(new Org(code + ".2", "新下级组织")).Id);
        await work.SaveChanges();

        var (rejected, _) = await client.PostGqlRequest(DeleteConfirmed, new { targets = new[] { new { id = root.Id, revision = root.Revision } }, expectedIds }, ignoreError: true);
        rejected["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe(GeexExceptionType.Conflict.Value);
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<Org>().Count(org => survivors.Contains(org.Id)).ShouldBe(survivors.Count);
    }

    [Fact]
    public async Task MoveRewritesAllDescendantsIncludingLegacyGapsAndOnlyLocalReferences()
    {
        var code = Code();
        var parent = Code();
        var member = await Seed(code, null);
        var foreign = await Seed(code, Code());
        using (var setup = ScopedService.CreateScope())
        {
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Attach(new Org(parent, "目标"));
            work.Attach(new Org(code + ".gap.leaf", "旧分部"));
            await work.SaveChanges();
        }
        using (var scope = ScopedService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var root = work.Query<Org>().Single(x => x.Id == member.RootId);
            var destination = work.Query<Org>().Single(x => x.Code == parent);
            await work.Request(new MoveOrgRequest(root.Id, root.Revision, new OrganizationReference(destination.Id, parent)));
            await work.SaveChanges();
        }

        var target = parent + "." + code;
        Verify(member, target, target + ".leaf");
        Verify(foreign, code, code + ".leaf");
        using var read = ScopedService.CreateScope();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IOrg>().Any(x => x.Code == target + ".gap.leaf").ShouldBeTrue();
        uow.Query<IOrg>().Any(x => x.Code == code + ".gap.leaf").ShouldBeFalse();
    }

    [Fact]
    public async Task NoHttpIdentityKeepsOrganizationAndTenantFilters()
    {
        async Task<string> Create(string tenantCode, string? orgCode)
        {
            using var scope = RootService.CreateScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var entity = work.Attach(new FlowSubmitTestEntity { OrgCode = orgCode });
            await work.SaveChanges();
            return entity.Id;
        }

        var local = Code();
        var shared = await Create(local, null);
        var restricted = await Create(local, Code());
        var foreign = await Create(Code(), null);
        var ids = new[] { shared, restricted, foreign };

        using var read = RootService.CreateScope();
        using var context = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(local);
        var user = read.ServiceProvider.GetRequiredService<ICurrentUser>();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        string[] VisibleIds() => uow.Query<FlowSubmitTestEntity>().Where(x => ids.Contains(x.Id))
            .Select(x => x.Id).ToArray();

        user.ClaimsIdentity.ShouldBeNull();
        string[] asAdmin;
        using (user.Change(GeexConstants.SuperAdminId))
            asAdmin = VisibleIds();
        var restored = VisibleIds();
        await TestExtensions.WriteBusinessEvidence(nameof(NoHttpIdentityKeepsOrganizationAndTenantFilters),
            new { shared, restricted, foreign, asAdmin, restored });
        asAdmin.ShouldBe([shared]);
        restored.ShouldBe([shared]);
        user.GetOrgCodes().ShouldBeEmpty();
    }

    [Fact]
    public async Task BatchReadResolvesEachUsersOwnOrganizations()
    {
        var code = Code();
        var members = new[] { await Seed(code, null), await Seed(code, Code()), await Seed(code, Code()) };
        foreach (var member in members)
        {
            using var client = SuperAdminClient;
            if (member.Tenant != null) client.DefaultRequestHeaders.Add("__tenant", member.Tenant);
            var (response, _) = await client.PostGqlRequest("""
                query($ids: [String!]!) {
                    users(filter: { id: { in: $ids } }) { items { id orgs { id directSubOrgs { id } } } }
                }
                """, new { ids = members.Select(m => m.Id).ToArray() });
            var user = response["data"]!["users"]!["items"]!.AsArray().Single(x => (string)x["id"]! == member.Id)!;
            user["id"]!.GetValue<string>().ShouldBe(member.Id);
            var orgs = user["orgs"]!.AsArray();
            orgs.Select(o => (string)o!["id"]!).ShouldBe([member.RootId, member.ChildId], ignoreOrder: true);
            var root = orgs.Single(o => (string)o!["id"]! == member.RootId)!;
            root["directSubOrgs"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(member.ChildId);
        }
    }

    [Theory]
    [InlineData("missingAction")]
    [InlineData("nullAction")]
    [InlineData("missingUsers")]
    [InlineData("nullUsers")]
    [InlineData("emptyUsers")]
    public async Task MembershipChangeRequiresAnExplicitActionAndMembers(string scenario)
    {
        var code = Code();
        var member = await Seed(code, null);
        using var client = SuperAdminClient;
        var organization = new { id = member.RootId, code };
        string[] userIds = [member.Id];
        object incomplete = scenario switch
        {
            "missingAction" => new { organization, userIds },
            "nullAction" => new { organization, userIds, add = (bool?)null },
            "missingUsers" => new { organization, add = false },
            "nullUsers" => new { organization, userIds = (string[]?)null, add = false },
            "emptyUsers" => new { organization, userIds = Array.Empty<string>(), add = false },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        const string mutation = """
            mutation($request: ChangeOrganizationMembersRequest!) { changeOrganizationMembers(request: $request) }
            """;
        var revision = await client.ReadIdentityRevision("users", member.Id);
        var (rejected, _) = await client.PostGqlRequest(mutation, new { request = incomplete }, ignoreError: true);
        Assert.NotNull(rejected["errors"]);
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.NotEqual("Unexpected Execution Error", (string?)error["message"]);
        if (scenario == "emptyUsers") Assert.Equal("VALIDATION_ERROR", (string?)error["extensions"]?["code"]);
        Assert.Equal(revision, await client.ReadIdentityRevision("users", member.Id));
        Verify(member, code, code + ".leaf");
    }

    [Fact]
    public async Task MembershipChangeDistinguishesAnExplicitRemovalFromAnAddition()
    {
        var code = Code();
        var member = await Seed(code, null);
        using var client = SuperAdminClient;
        foreach (var add in new[] { false, true })
        {
            var request = new { organization = new { id = member.RootId, code }, userIds = new[] { member.Id }, add };
            var (result, _) = await client.PostGqlRequest("""
                mutation($request: ChangeOrganizationMembersRequest!) { changeOrganizationMembers(request: $request) }
                """, new { request });
            Assert.True((bool)result["data"]!["changeOrganizationMembers"]!);
            Verify(member, add ? [code + ".leaf", code] : [code + ".leaf"]);
        }
    }

    [Fact]
    public async Task HostNullAndEmptyTenantReferencesResolveTogether()
    {
        var code = Code();
        var a = await Seed(code, null);
        var b = await Seed(code, Code());
        string id;
        using (var scope = ScopedService.CreateScope())
        {
            using var host = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("");
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = uow.Create(new CreateUserRequest
            {
                Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(a.RootId, code)], RoleIds = [a.RoleId]
            });
            user.TenantCode.ShouldBe("");
            id = user.Id;
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        await client.PostGqlRequest("mutation($request: ChangeOrganizationMembersRequest!) { changeOrganizationMembers(request: $request) }",
            new { request = new { userIds = new[] { a.Id, id }, organization = new { id = a.ExtraId, code = a.ExtraCode }, add = true } });
        Verify(a, code, code + ".leaf", a.ExtraCode);
        Verify(a with { Id = id }, code, a.ExtraCode);
        Verify(b, code, code + ".leaf");
    }

    [Theory]
    [InlineData("createUser", "CreateUserRequest", false)]
    [InlineData("createUser", "CreateUserRequest", true)]
    [InlineData("editUser", "EditUserRequest", false)]
    [InlineData("editUser", "EditUserRequest", true)]
    [InlineData("assignOrgs", "AssignOrgRequest", false)]
    [InlineData("assignOrgs", "AssignOrgRequest", true)]
    [InlineData("changeOrganizationMembers", "ChangeOrganizationMembersRequest", false)]
    [InlineData("changeOrganizationMembers", "ChangeOrganizationMembersRequest", true)]
    public async Task A_selection_made_before_recode_requires_review(string operation, string input, bool reuseCode)
    {
        var code = Code();
        var member = await Seed(code, Code());
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", member.Tenant);
        var (read, _) = await client.PostGqlRequest("""
            query { orgsCache { id code } }
            """);
        var selection = read["data"]!["orgsCache"]!.AsArray().Single(row => (string)row!["code"]! == member.ExtraCode)!;
        var originalId = (string)selection["id"]!;
        var revision = await client.ReadIdentityRevision("users", member.Id);
        using (var move = RootService.CreateScope())
        using (move.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(member.Tenant))
        {
            var work = move.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Query<Org>().Single(o => o.Id == originalId).SetCode(Code());
            await work.SaveChanges();
            if (reuseCode)
            {
                work.Attach(new Org(member.ExtraCode, "复用旧编码"));
                await work.SaveChanges();
            }
        }

        var username = Code();
        var organizations = new[] { new { id = originalId, code = member.ExtraCode } };
        object request = operation switch
        {
            "createUser" => new { username, password = "Password123!".ToMd5(), organizations },
            "editUser" => new { id = member.Id, revision, organizations },
            "assignOrgs" => new { userOrgsMap = new[] { new { userId = member.Id, revision, organizations } } },
            _ => new { userIds = new[] { member.Id }, organization = organizations[0], add = true }
        };
        var fields = operation is "createUser" or "editUser" ? " { id }" : "";
        using var response = await client.PostAsJsonAsync(GqlEndpoint, new
        {
            query = $"mutation($request: {input}!) {{ {operation}(request: $request){fields} }}",
            variables = new { request }
        });
        var result = await response.Content.ReadFromJsonAsync<JsonNode>();
        var error = result!["errors"]![0]!["extensions"]!;
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ((string?)error["code"]).ShouldBe("Conflict");
        ((string?)error["reason"]).ShouldBe("SelectionChanged");
        ((string?)error["field"]).ShouldBe("organizations");
        Verify(member, code, code + ".leaf");
        using var after = RootService.CreateScope();
        using var tenant = after.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(member.Tenant);
        after.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Any(x => x.Username == username).ShouldBeFalse();
    }

    [Theory]
    [InlineData("editUser")]
    [InlineData("assignOrgs")]
    public async Task CanResubmitLocalCodeSharedByOtherTenants(string action)
    {
        var code = Code();
        var a = await Seed(code, Code());
        var b = await Seed(code, Code());
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", a.Tenant);
        if (action == "editUser")
            await client.PostGqlRequest("mutation($request: EditUserRequest!) { editUser(request: $request) { id } }",
                new { request = new { id = a.Id, revision = await client.ReadIdentityRevision("users", a.Id), organizations = new[] { new { id = a.RootId, code } }, roleIds = new[] { a.RoleId } } });
        else
            await client.PostGqlRequest("mutation($request: AssignOrgRequest!) { assignOrgs(request: $request) }",
                new { request = new { userOrgsMap = new[] { new { userId = a.Id, revision = await client.ReadIdentityRevision("users", a.Id), organizations = new[] { new { id = a.RootId, code } } } } } });
        Verify(a, code);
        Verify(b, code, code + ".leaf");
    }

    [Theory]
    [InlineData("editOrg")]
    [InlineData("editRole")]
    [InlineData("assignOrgs")]
    [InlineData("assignRoles")]
    [InlineData("addMember")]
    [InlineData("mixedTenants")]
    public async Task RejectsForeignReferencesBeforeChangingMembers(string action)
    {
        var code = Code();
        var a = await Seed(code, Code());
        var b = await Seed(code, Code());
        var organizations = new[] { new { id = b.ExtraId, code = b.ExtraCode } };
        var foreignRoles = new[] { b.RoleId };
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", a.Tenant);
        var revision = await client.ReadIdentityRevision("users", a.Id);
        (string operation, object request) = action switch
        {
            "editOrg" => ("editUser(request: $request) { id }", (object)new { id = a.Id, revision, organizations }),
            "editRole" => ("editUser(request: $request) { id }", new { id = a.Id, revision, roleIds = foreignRoles }),
            "assignOrgs" => ("assignOrgs(request: $request)", new { userOrgsMap = new[] { new { userId = a.Id, revision, organizations } } }),
            "assignRoles" => ("assignRoles(request: $request)", new { targets = new[] { new { id = a.Id, revision } }, roles = foreignRoles }),
            "addMember" => ("changeOrganizationMembers(request: $request)", new { userIds = new[] { a.Id }, organization = organizations[0], add = true }),
            _ => ("changeOrganizationMembers(request: $request)", new { userIds = new[] { a.Id, b.Id }, organization = new { id = a.RootId, code }, add = false })
        };
        var inputType = action switch
        {
            "editOrg" or "editRole" => "EditUserRequest",
            "assignOrgs" => "AssignOrgRequest",
            "assignRoles" => "AssignRoleRequest",
            _ => "ChangeOrganizationMembersRequest"
        };
        var (response, _) = await client.PostGqlRequest($"mutation($request: {inputType}!) {{ {operation} }}",
            new { request }, ignoreError: true);
        ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("VALIDATION_ERROR");
        Verify(a, code, code + ".leaf");
        Verify(b, code, code + ".leaf");
    }

    [Theory]
    [InlineData("missingRole")]
    [InlineData("foreignRole")]
    [InlineData("missingOrg")]
    [InlineData("foreignOrg")]
    [InlineData("ambiguousOrg")]
    public async Task DirectAssignmentRejectsInvalidReferencesBeforeChangingMembership(string kind)
    {
        var code = Code();
        var member = await Seed(code, null);
        var foreign = await Seed(code, Code());
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (kind == "ambiguousOrg") await SeedLegacyOrg(work, member.ExtraCode);
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        var error = Should.Throw<BusinessException>(() =>
        {
            switch (kind)
            {
                case "missingRole": user.AssignRoles(member.RoleId, ObjectId.GenerateNewId().ToString()); break;
                case "foreignRole": user.AssignRoles(member.RoleId, foreign.RoleId); break;
                case "missingOrg": user.AssignOrgs(code, Code()); break;
                case "foreignOrg": user.AssignOrgs(code, foreign.ExtraCode); break;
                case "ambiguousOrg": user.AssignOrgs(code, member.ExtraCode); break;
            }
        });
        error.ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
        user.OrgCodes.ShouldBe([code, code + ".leaf"]);
        user.RoleIds.ShouldBe([member.RoleId]);
        work.GetEnforcer().GetRolesForUser(member.Id).ShouldBe([member.RoleId]);
        await work.SaveChanges();
        Verify(member, code, code + ".leaf");
    }

    [Fact]
    public async Task DirectAssignmentResolvesTrackedReferencesAndReplacesMembershipOnce()
    {
        var member = await Seed(Code(), null);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        var org = work.Attach(new Org(Code(), "待保存组织"));
        var role = work.Attach(new Role(Code()));
        user.AssignOrgs(org.Code, org.Code);
        user.AssignRoles(role.Id, role.Id);
        work.GetEnforcer().GetRolesForUser(user.Id).ShouldBe([role.Id]);
        await work.SaveChanges();
        Verify(member with { RoleId = role.Id }, org.Code);

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        read.GetEnforcer().GetRolesForUser(user.Id).ShouldBe([role.Id]);
        var saved = read.Query<IUser>().Single(x => x.Id == user.Id);
        saved.Orgs.ToList().Single().Id.ShouldBe(org.Id);
        saved.Roles.ToList().Single().Id.ShouldBe(role.Id);
    }

    [Fact]
    public async Task DirectAssignmentUsesTheRenamedCodeBeforeCommit()
    {
        var code = Code();
        var member = await Seed(code, null);
        var renamed = Code();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        work.Query<IOrg>().Single(x => x.Id == member.RootId).SetCode(renamed);
        Should.Throw<BusinessException>(() => user.AssignOrgs(code)).ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
        user.AssignOrgs(renamed + ".leaf");
        await work.SaveChanges();
        Verify(member, renamed + ".leaf");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChildInheritsRenamedParentMembersWithOrWithoutIntermediateSave(bool saveBeforeCreate)
    {
        var code = Code();
        var renamed = Code();
        var child = renamed + ".child";
        var member = await Seed(code, Code());
        var foreign = await Seed(code, Code());
        using var scope = RootService.CreateScope();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(member.Tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        work.Query<IOrg>().Single(x => x.Id == member.RootId).SetCode(renamed);
        if (saveBeforeCreate) await work.SaveChanges();
        else Verify(member, code, code + ".leaf");

        await work.Request(CreateOrgRequest.New(child, "新分部", OrgTypeEnum.Default));
        user.OrgCodes.ShouldBe([renamed, renamed + ".leaf", child]);
        await work.SaveChanges();
        Verify(member, renamed, renamed + ".leaf", child);
        Verify(foreign, code, code + ".leaf");
    }

    [Fact]
    public async Task MoveAndRecodeExposeCurrentMembershipToNestedImport()
    {
        var code = Code();
        var member = await Seed(code, null);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = work.Query<IOrg>().Single(x => x.Id == member.RootId);
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        user.AssignOrgs(code, member.ExtraCode, code + ".leaf");
        root.MoveToParent(new(root.Id, root.Revision, new OrganizationReference(member.ExtraId, member.ExtraCode)));
        var moved = member.ExtraCode + "." + code;
        user.OrgCodes.ShouldBe([moved, member.ExtraCode, moved + ".leaf"]);
        var renamed = Code();
        root.SetCode(renamed);
        user.OrgCodes.ShouldBe([renamed, member.ExtraCode, renamed + ".leaf"]);

        var branch = renamed + ".leaf.branch";
        var child = branch + ".child";
        var result = await work.Request(ImportOrgRequest.New([
            new ImportOrgItem { Code = child, Name = "小组" },
            new ImportOrgItem { Code = branch, Name = "分部" }
        ]));
        result.Select(x => x.Code).ShouldBe([child, branch]);
        user.OrgCodes.ShouldBe([renamed, member.ExtraCode, renamed + ".leaf", branch, child]);
        await work.SaveChanges();
        Verify(member, renamed, member.ExtraCode, renamed + ".leaf", branch, child);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ReusingPersistedOrgCodeIsIndependentOfWriteOrder(bool holderFirst, bool late)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var first = await work.Request(CreateOrgRequest.New(Code(), "甲", OrgTypeEnum.Default));
        var second = await work.Request(CreateOrgRequest.New(Code(), "乙", OrgTypeEnum.Default));
        await work.SaveChanges();
        var (holder, recipient) = (string.CompareOrdinal(first.Id, second.Id) < 0) == holderFirst
            ? (first, second) : (second, first);
        var released = holder.Code;
        var replacement = Code();
        holder.SetCode(replacement);
        if (late)
        {
            // 第二轮才改码, 确保两组织都已执行第一轮保存拦截.
            work.Attach(new FinalEdit { Edit = () => work.Attach(new FinalEdit { Edit = () => recipient.SetCode(released) }) });
        }
        else recipient.SetCode(released);
        await work.SaveChanges();

        using var check = RootService.CreateScope();
        var orgs = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IOrg>();
        orgs.Single(x => x.Code == released).Id.ShouldBe(recipient.Id);
        orgs.Single(x => x.Code == replacement).Id.ShouldBe(holder.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReusingPersistedOrgCodesInASwapPreservesTheUniqueIndexAcrossCommitOrRollback(bool commit)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var a = Code();
        var b = Code();
        var first = await work.Request(CreateOrgRequest.New(a, "甲", OrgTypeEnum.Default));
        var second = await work.Request(CreateOrgRequest.New(b, "乙", OrgTypeEnum.Default));
        await work.SaveChanges();
        await using (work.StartExplicitTransaction())
        {
            first.SetCode(Code());
            second.SetCode(a);
            first.SetCode(b);
            await work.SaveChanges();
            if (commit) await work.CommitExplicitTransaction();
        }

        using var check = RootService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<Org>().Single(x => x.Code == a).Id.ShouldBe(commit ? second.Id : first.Id);
        reader.Query<Org>().Single(x => x.Code == b).Id.ShouldBe(commit ? first.Id : second.Id);
        var filter = Builders<Org>.Filter;
        var ids = new[] { first.Id, second.Id };
        var indexed = filter.In(x => x.Id, ids) & filter.Eq("CodeScope", "");
        (await reader.DbContext.Collection<Org>().CountDocumentsAsync(indexed)).ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReusingOldCodeKeepsNewAssignmentsSeparateFromOriginalOrg(bool discardOriginal)
    {
        var member = await Seed(Code(), null);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var code = Code();
        var original = await work.Request(CreateOrgRequest.New(code, "原组织", OrgTypeEnum.Default));
        original.SetCode(Code());
        var replacement = await work.Request(CreateOrgRequest.New(code, "新组织", OrgTypeEnum.Default));
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        user.AssignOrgs(code);
        if (discardOriginal) await original.DeleteAsync();
        await work.SaveChanges();
        Verify(member, code);
        using var read = RootService.CreateScope();
        var orgs = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IOrg>();
        orgs.Single(x => x.Code == code).Id.ShouldBe(replacement.Id);
        orgs.Any(x => x.Id == original.Id).ShouldBe(!discardOriginal);
    }

    [Fact]
    public async Task TransferFromRenamedOrgRollsBackWithTheOuterTransaction()
    {
        var code = Code();
        var renamed = Code();
        var member = await Seed(code, null);
        using (var scope = RootService.CreateScope())
        {
            using var admin = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await using var transaction = work.StartExplicitTransaction();
            work.Query<IOrg>().Single(x => x.Id == member.RootId).SetCode(renamed);
            await work.Request(new TransferOrganizationMembersRequest
            {
                SourceOrgId = member.RootId, TargetOrgId = work.Query<IOrg>().Single(x => x.Code == member.ExtraCode).Id,
                SourceOrgCode = renamed, TargetOrgCode = member.ExtraCode,
                Members = [new(member.Id, work.Query<IUser>().Single(x => x.Id == member.Id).Revision)]
            });
            await work.SaveChanges();
            work.Query<IUser>().Single(x => x.Id == member.Id).OrgCodes.ShouldBe([renamed + ".leaf", member.ExtraCode]);
            Verify(member, code, code + ".leaf");
        }
        Verify(member, code, code + ".leaf");
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IOrg>().Single(x => x.Id == member.RootId)
            .Code.ShouldBe(code);
    }

    [Fact]
    public async Task DirectAssignmentWithSameMembershipKeepsStoredUserTimestamp()
    {
        var code = Code();
        var member = await Seed(code, null);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Id == member.Id);
        var before = user.ModifiedOn;
        if (user.OrgCodes is IList<string> orgs) Should.Throw<NotSupportedException>(() => orgs.Clear());
        if (user.RoleIds is IList<string> roles) Should.Throw<NotSupportedException>(() => roles.Clear());
        user.AssignOrgs(code, code + ".leaf");
        user.AssignRoles(member.RoleId);
        await work.SaveChanges();

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = read.Query<IUser>().Single(x => x.Id == member.Id);
        saved.ModifiedOn.ShouldBe(before);
        saved.OrgCodes.ShouldBe([code, code + ".leaf"]);
        saved.RoleIds.ShouldBe([member.RoleId]);
    }

    [Fact]
    public async Task InvalidLastOrganizationAssignmentDoesNotChangeFirstTrackedMember()
    {
        var code = Code();
        var first = await Seed(code, null);
        var second = await Seed(Code(), null);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var request = new AssignOrgRequest
        {
            UserOrgsMap =
            [
                new() { UserId = first.Id, Revision = work.Query<User>().Single(x => x.Id == first.Id).Revision, Organizations = [new(first.ExtraId, first.ExtraCode)] },
                new() { UserId = second.Id, Revision = work.Query<User>().Single(x => x.Id == second.Id).Revision, Organizations = [new(Code(), Code())] }
            ]
        };
        var error = await Should.ThrowAsync<BusinessException>(() => work.Request(request));
        error.ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
        work.Query<IUser>().Single(x => x.Id == first.Id).OrgCodes.ShouldBe([code, code + ".leaf"]);
        Verify(first, code, code + ".leaf");
    }

    [Fact]
    public async Task DuplicateLocalCodeCannotMaskAMissingCode()
    {
        var code = Code();
        var a = await Seed(code, null);
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await SeedLegacyOrg(uow, a.ExtraCode);
        }
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("mutation($request: EditUserRequest!) { editUser(request: $request) { id } }",
            new { request = new { id = a.Id, revision = await client.ReadIdentityRevision("users", a.Id), organizations = new[] { new { id = a.ExtraId, code = a.ExtraCode }, new { id = Code(), code = Code() } } } }, ignoreError: true);
        ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("VALIDATION_ERROR");
        Verify(a, code, code + ".leaf");
    }

    [Fact]
    public async Task HostOrganizationImportLeavesTenantOrganizationIntact()
    {
        var code = Code();
        var a = await Seed(code, Code());
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("mutation($request: ImportOrgRequest!) { importOrg(request: $request) { id } }",
            new { request = new { orgItems = new[] { new { code, name = "宿主总部" } } } });
        ((string)response["data"]!["importOrg"]![0]!["id"]!).ShouldNotBe(a.RootId);
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(a.Tenant);
        uow.Query<IOrg>().Single(o => o.Id == a.RootId).Name.ShouldBe("总部");
    }

    [Fact]
    public async Task HostUserCreationRejectsForeignRolesAndOrganizations()
    {
        var a = await Seed(Code(), Code());
        using var client = SuperAdminClient;
        var username = Code();
        var (response, _) = await client.PostGqlRequest("mutation($request: CreateUserRequest!) { createUser(request: $request) { id } }",
            new { request = new { username, password = "Password123!".ToMd5(), organizations = new[] { new { id = a.ExtraId, code = a.ExtraCode } }, roleIds = new[] { a.RoleId } } }, ignoreError: true);
        ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("VALIDATION_ERROR");
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IUser>().Any(u => u.Username == username).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewChildAddsOnlyMembersOfTheCurrentTenantParent(bool import)
    {
        var code = Code();
        var a = await Seed(code, null);
        var b = await Seed(code, Code());
        using var client = SuperAdminClient;
        if (import)
            await client.PostGqlRequest("mutation($request: ImportOrgRequest!) { importOrg(request: $request) { id } }",
                new { request = new { orgItems = new[] { new { parentOrgCode = code, code = "other", name = "新分部" } } } });
        else
            await client.PostGqlRequest("mutation($request: CreateOrgRequest!) { createOrg(request: $request) { id } }",
                new { request = new { code = code + ".other", name = "新分部" } });
        Verify(a, code, code + ".leaf", code + ".other");
        Verify(b, code, code + ".leaf");
    }

    [Fact]
    public async Task RenameAndCreateInOneMutationInheritOnlyCurrentParentMembers()
    {
        var code = Code();
        var member = await Seed(code, null);
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var remaining = work.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(member.RootId, code)]
        });
        await work.SaveChanges();
        var renamed = Code();
        var child = renamed + ".child";
        using var client = SuperAdminClient;
        const string mutation = """
            mutation($rename: UpdateOrgRequest!, $remove: ChangeOrganizationMembersRequest!, $child: CreateOrgRequest!) {
              updateOrg(request: $rename) { code }
              changeOrganizationMembers(request: $remove)
              createOrg(request: $child) { code }
            }
            """;
        var variables = new
        {
            rename = new { id = member.RootId, revision = await client.ReadIdentityRevision("orgs", member.RootId), code = renamed },
            remove = new { organization = new { id = member.RootId, code = renamed }, userIds = new[] { member.Id }, add = false },
            child = new { code = child, name = "新分部" }
        };
        var (response, _) = await client.PostGqlRequest(mutation, variables);
        response["errors"].ShouldBeNull();
        var data = response["data"]!;
        data["updateOrg"]!["code"]!.GetValue<string>().ShouldBe(renamed);
        data["changeOrganizationMembers"]!.GetValue<bool>().ShouldBeTrue();
        data["createOrg"]!["code"]!.GetValue<string>().ShouldBe(child);
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var inherited = saved.Query<IUser>().Single(x => x.Id == remaining.Id).OrgCodes;
        var removed = saved.Query<IUser>().Single(x => x.Id == member.Id).OrgCodes;
        await TestExtensions.WriteBusinessEvidence(nameof(RenameAndCreateInOneMutationInheritOnlyCurrentParentMembers),
            new { mutation, variables, response, code, remaining.Id, inherited, removed });
        inherited.ShouldBe([renamed, child]);
        removed.ShouldBe([renamed + ".leaf"]);
    }

    [Fact]
    public async Task ImportInheritsMembershipThroughNewIntermediateParents()
    {
        var code = Code();
        var member = await Seed(code, null);
        using var client = SuperAdminClient;
        var orgItems = new[]
        {
            new { parentOrgCode = code, code = "other", name = "分部" },
            new { parentOrgCode = code + ".other", code = "child", name = "小组" }
        };
        await client.PostGqlRequest("mutation($request: ImportOrgRequest!) { importOrg(request: $request) { id } }",
            new { request = new { orgItems } });
        Verify(member, code, code + ".leaf", code + ".other", code + ".other.child");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportChildFirstInheritsMembershipAndReturnsInputOrder(bool explicitParent)
    {
        var code = Code();
        var member = await Seed(code, null);
        var foreign = await Seed(code, Code());
        var branch = code + ".other";
        var child = branch + ".child";
        var orgItems = new[]
        {
            new { parentOrgCode = explicitParent ? branch : null, code = explicitParent ? "child" : child, name = "小组" },
            new { parentOrgCode = explicitParent ? code : null, code = explicitParent ? "other" : branch, name = "分部" }
        };
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("mutation($request: ImportOrgRequest!) { importOrg(request: $request) { code } }",
            new { request = new { orgItems } });
        response["data"]!["importOrg"]![0]!["code"]!.GetValue<string>().ShouldBe(child);
        response["data"]!["importOrg"]![1]!["code"]!.GetValue<string>().ShouldBe(branch);
        Verify(member, code, code + ".leaf", branch, child);
        Verify(foreign, code, code + ".leaf");
    }

    [Fact]
    public async Task ReimportDoesNotBackfillAnExistingChild()
    {
        var code = Code();
        var member = await Seed(code, null);
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Query<User>().Single(x => x.Id == member.Id).AssignOrgs([code]);
            await work.SaveChanges();
        }
        using var client = SuperAdminClient;
        await client.PostGqlRequest("mutation($request: ImportOrgRequest!) { importOrg(request: $request) { id } }",
            new { request = new { orgItems = new[] { new { code = code + ".leaf", name = "已有分部" } } } });
        Verify(member, code);
    }

    [Fact]
    public async Task EntityCreationPersistsAssignmentsAndDeactivation()
    {
        var code = Code();
        var member = await Seed(code, null);
        var day = DateTimeOffset.UtcNow.AddDays(7).ToString("yyyy-MM-dd");
        string id;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = work.Create(new CreateUserRequest
            {
                Username = Code(), Password = "Password123!".ToMd5(),
                RoleIds = [member.RoleId], Organizations = [new(member.RootId, code)], DeactivationDate = day
            });
            id = user.Id;
            await work.SaveChanges();
        }
        Verify(member with { Id = id }, code);
        using var read = RootService.CreateScope();
        var fresh = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        fresh.Query<User>().Single(x => x.Id == id).DeactivationDate.ShouldBe(day);
        read.ServiceProvider.GetRequiredService<Geex.Extensions.Authorization.IRbacEnforcer>().GetRolesForUser(id).ShouldContain(member.RoleId);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("mixed")]
    [InlineData("empty")]
    [InlineData("duplicate")]
    public async Task BatchDeletionRequiresAllDistinctTargets(string selection)
    {
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = work.Attach(new Org(Code(), "待删除"));
        await work.SaveChanges();
        var missing = ObjectId.GenerateNewId().ToString();
        string[] ids = selection switch
        {
            "empty" => [],
            "missing" => [missing],
            "mixed" => [org.Id, missing],
            _ => [org.Id, org.Id]
        };
        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest(DeleteConfirmed, new { targets = ids.Select(id => new { id, revision = org.Revision }), expectedIds = new[] { org.Id } }, ignoreError: true);
        if (selection == "duplicate")
            result["data"]!["deleteOrg"]!.GetValue<bool>().ShouldBeTrue();
        else
            result["errors"].ShouldNotBeNull();
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>()
            .Any(x => x.Id == org.Id).ShouldBe(selection != "duplicate");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscardUnsavedOrganizationProducesNeitherCreateNorDeleteEvent(bool byInterface)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var draft = new Org(Code(), "取消新增");
        IOrg org = byInterface ? work.Attach<IOrg>(draft) : work.Attach(draft);
        work.DbContext.DomainEvents.OfType<Geex.Notifications.EntityCreatedEvent<Org>>()
            .Count(x => x.entity == draft).ShouldBe(1);
        await org.DeleteAsync();
        work.DbContext.DomainEvents.OfType<Geex.Notifications.EntityCreatedEvent<IOrg>>()
            .ShouldNotContain(x => x.entity == org);
        work.DbContext.DomainEvents.OfType<Geex.Notifications.EntityCreatedEvent<Org>>()
            .ShouldNotContain(x => x.entity == org);
        work.DbContext.DomainEvents.OfType<Geex.Notifications.EntityDeletedEvent<Org>>()
            .ShouldNotContain(x => x.EntityId == org.Id);
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == org.Id).ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrackedOrganizationDeletionCommitsOnlyWithTransactions(bool transactions)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = work.Attach(new Org(Code(), "等待提交"));
        await work.SaveChanges();
        work.DbContext.SupportTransaction = transactions;
        if (transactions)
            await org.DeleteAsync();
        else
            await Should.ThrowAsync<InvalidOperationException>(() => org.DeleteAsync());
        work.Query<Org>().Any(x => x.Id == org.Id).ShouldBe(!transactions);
        using (var read = RootService.CreateScope())
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == org.Id).ShouldBeTrue();
        await work.SaveChanges();
        using var saved = RootService.CreateScope();
        saved.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == org.Id).ShouldBe(!transactions);
    }

    [Theory]
    [InlineData("collection")]
    [InlineData("mixed")]
    [InlineData("ids")]
    [InlineData("standalone")]
    [InlineData("expression")]
    public async Task EachDeletionEntryUsesTheTrackedEntitiesAndTheirRules(string entry)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = work.Attach(new Org(Code(), "删除入口"));
        if (entry == "expression") work.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(org.Id, org.Code)]
        });
        await work.SaveChanges();
        switch (entry)
        {
            case "mixed":
                using (var other = RootService.CreateScope())
                {
                    var foreign = other.ServiceProvider.GetRequiredService<IUnitOfWork>().Attach(new Org(Code(), "另一工作单元"));
                    await Should.ThrowAsync<InvalidOperationException>(() =>
                        global::MongoDB.Entities.Extensions.DeleteAsync(new[] { org, foreign }));
                }
                break;
            case "collection":
                (await global::MongoDB.Entities.Extensions.DeleteAsync(new[] { org, org })).ShouldBe(1);
                break;
            case "standalone":
                work.DbContext.SupportTransaction = false;
                await Should.ThrowAsync<InvalidOperationException>(() => work.DeleteAsync<Org>(org.Id));
                break;
            case "ids":
                await Should.ThrowAsync<BusinessException>(() => work.DeleteAsync<Org>([org.Id, ObjectId.GenerateNewId().ToString()]));
                break;
            case "expression":
                await Should.ThrowAsync<BusinessException>(() => work.DeleteAsync<Org>(x => x.Id == org.Id));
                break;
        }
        using (var check = RootService.CreateScope())
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == org.Id).ShouldBeTrue();

        await work.SaveChanges();
        using var saved = RootService.CreateScope();
        saved.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == org.Id)
            .ShouldBe(entry is "mixed" or "ids" or "expression" or "standalone");
    }

    [Fact]
    public async Task DeletionRegistersOneEventForAnAttachedEntity()
    {
        var code = Code();
        var member = await Seed(code, null);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = work.Query<Org>().Single(x => x.Code == member.ExtraCode);
        await new OrgMutation(work).DeleteOrg([new(org.Id, org.Revision)], [org.Id]);
        work.DbContext.DomainEvents.OfType<Geex.Notifications.EntityDeletedEvent<Org>>()
            .Count(x => x.EntityId == org.Id).ShouldBe(1);
        await work.SaveChanges();
        using var check = RootService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Any(x => x.Id == org.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task RenameCascadesToOnlyTheSelectedTenant()
    {
        var code = Code();
        var next = Code();
        var a = await Seed(code, Code());
        var b = await Seed(code, Code());
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", a.Tenant);
        await client.PostGqlRequest("mutation($request: UpdateOrgRequest!) { updateOrg(request: $request) { id } }",
            new { request = new { id = a.RootId, revision = await client.ReadIdentityRevision("orgs", a.RootId), code = next } });
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (current.Change(a.Tenant))
            uow.Query<IOrg>().Single(o => o.Id == a.ChildId).Code.ShouldBe(next + ".leaf");
        using (current.Change(b.Tenant))
            uow.Query<IOrg>().Single(o => o.Id == b.ChildId).Code.ShouldBe(code + ".leaf");
        Verify(a, next, next + ".leaf");
        Verify(b, code, code + ".leaf");
    }

    [Fact]
    public async Task HostUserHistoryIncludesChangesWithoutTenantField()
    {
        var member = await Seed(Code(), "");
        using var client = SuperAdminClient;
        var (edited, _) = await client.PostGqlRequest("""
            mutation($id: String!, $revision: String!) { editUser(request: { id: $id, revision: $revision, isEnable: false }) { id isEnable } }
            """, new { id = member.Id, revision = await client.ReadIdentityRevision("users", member.Id) });
        edited["errors"].ShouldBeNull();
        edited["data"]!["editUser"]!["isEnable"]!.GetValue<bool>().ShouldBeFalse();
        using (var scope = RootService.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
            var changed = await db.Collection<UserChangeRecord>().UpdateOneAsync(x => x.UserId == member.Id,
                Builders<UserChangeRecord>.Update.Unset(x => x.TenantCode));
            changed.ModifiedCount.ShouldBe(1);
        }

        var (response, _) = await client.PostGqlRequest("""
            query($id: String!) {
                userChangeRecords(userId: $id) { totalCount items { userId changes { key } } }
            }
            """, new { id = member.Id });
        response["errors"].ShouldBeNull();
        var history = response["data"]!["userChangeRecords"]!;
        await TestExtensions.WriteBusinessEvidence(nameof(HostUserHistoryIncludesChangesWithoutTenantField),
            new { member.Id, history });
        history["totalCount"]!.GetValue<int>().ShouldBe(1);
        var item = history["items"]!.AsArray().Single()!;
        item["userId"]!.GetValue<string>().ShouldBe(member.Id);
        item["changes"]!.AsArray().Single()!["key"]!.GetValue<string>().ShouldBe("isEnable");
    }

    [Fact]
    public async Task LegacyHostRoleCodeCannotBeCreatedTwice()
    {
        var roleCode = Code();
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Attach(new Role(roleCode));
            await work.SaveChanges();
            var changed = await work.DbContext.Collection<Role>().UpdateOneAsync(x => x.Id == role.Id,
                Builders<Role>.Update.Unset(x => x.TenantCode));
            changed.ModifiedCount.ShouldBe(1);
        }

        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("""
            mutation($roleCode: String!) { createRole(request: { roleCode: $roleCode, roleName: "Duplicate" }) { id } }
            """, new { roleCode }, ignoreError: true);
        using var read = RootService.CreateScope();
        var names = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>()
            .Where(x => x.Code == roleCode).Select(x => x.Name).ToList();
        var error = response["errors"]?[0];
        await TestExtensions.WriteBusinessEvidence(nameof(LegacyHostRoleCodeCannotBeCreatedTwice),
            new { roleCode, names, code = error?["extensions"]?["code"] });
        names.ShouldBe([roleCode]);
        error!["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
        error["message"]!.GetValue<string>().ShouldContain("角色重复");
    }

    [Fact]
    public async Task LateDefaultSelectionCannotReplaceTheNewDefaultFromAnOldList()
    {
        var tenant = Code();
        using var scope = RootService.CreateScope();
        using var local = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var first = work.Create(new CreateRoleRequest { RoleCode = Code(), RoleName = Code() });
        var second = work.Create(new CreateRoleRequest { RoleCode = Code(), RoleName = Code() });
        await work.SaveChanges();
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", tenant);
        var defaultRoleRevision = await client.ReadDefaultRoleRevision();
        var winner = new { roleId = first.Id, revision = first.Revision, defaultRoleRevision };
        var original = new { roleId = second.Id, revision = second.Revision, defaultRoleRevision };
        const string select = "mutation($request: SetRoleDefaultRequest!) { setRoleDefault(request: $request) }";
        await client.PostGqlRequest(select, new { request = winner });
        var (stale, _) = await client.PostGqlRequest(select, new { request = original }, ignoreError: true);
        using var read = RootService.CreateScope();
        using var view = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var current = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Role>().Single(x => x.IsDefault);
        Assert.Equal(first.Id, current.Id);
        Assert.Equal("RevisionChanged", (string?)stale["errors"]![0]!["extensions"]!["reason"]);
        var updated = await client.ReadDefaultRoleRevision();
        Assert.NotEqual(defaultRoleRevision, updated);
        await client.PostGqlRequest(select, new { request = original with { defaultRoleRevision = updated } });
        Assert.NotEqual(updated, await client.ReadDefaultRoleRevision());
    }

    [Fact]
    public async Task SettingDefaultRoleChangesOnlyTheSelectedTenant()
    {
        async Task<string> CreateRole(string tenant, bool isDefault)
        {
            using var scope = RootService.CreateScope();
            using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Create(new CreateRoleRequest { RoleCode = Code(), RoleName = Code(), IsDefault = isDefault, DefaultRoleRevision = "" });
            await work.SaveChanges();
            return role.Id;
        }

        var tenant = Code();
        var previous = await CreateRole(tenant, true);
        var selected = await CreateRole(tenant, false);
        var other = Code();
        var foreign = await CreateRole(other, true);
        using var admin = SuperAdminClient;
        admin.DefaultRequestHeaders.Add("__tenant", tenant);
        var (response, _) = await admin.PostGqlRequest("""
            mutation($request: SetRoleDefaultRequest!) { setRoleDefault(request: $request) }
            """, new { request = new { roleId = selected, revision = await admin.ReadIdentityRevision("roles", selected),
                defaultRoleRevision = await admin.ReadDefaultRoleRevision() } });
        response["errors"].ShouldBeNull();
        response["data"]!["setRoleDefault"]!.GetValue<bool>().ShouldBeTrue();

        using var read = RootService.CreateScope();
        var ids = new[] { previous, selected, foreign };
        var current = read.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var local = current.Change(tenant);
        var roles = work.Query<IRole>().Where(x => ids.Contains(x.Id)).ToList().ToDictionary(x => x.Id, x => x.IsDefault);
        roles.ContainsKey(foreign).ShouldBeFalse();
        using (current.Change(other))
            roles.Add(foreign, work.Query<IRole>().Single(x => x.Id == foreign).IsDefault);
        await TestExtensions.WriteBusinessEvidence(nameof(SettingDefaultRoleChangesOnlyTheSelectedTenant),
            new { previous, selected, foreign, roles });
        roles[previous].ShouldBeFalse();
        roles[selected].ShouldBeTrue();
        roles[foreign].ShouldBeTrue();
    }
}
