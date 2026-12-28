using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

public sealed class FixedOrgRecord : Entity<FixedOrgRecord>, ITenantFilteredEntity, IOrgFilteredEntity
{
    public string? TenantCode { get; set; }
    public string? OrgCode { get; set => field ??= value; }
}

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Reused_code_cannot_redirect_an_approval_selection_made_before_the_request(bool template, bool alsoInReplacement)
    {
        var code = "selected_" + ObjectId.GenerateNewId();
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = await work.Request(CreateOrgRequest.New(code, "销售一部", OrgTypeEnum.Default));
        var selected = new OrganizationReference(original.Id, code);
        var owner = work.Create(new CreateUserRequest { Username = code, Password = "Password123!", Organizations = [selected] });
        await work.SaveChanges();

        original.SetCode(code + "_renamed");
        await work.SaveChanges();
        var replacement = await work.Request(CreateOrgRequest.New(code, "销售二部", OrgTypeEnum.Default));
        if (alsoInReplacement) owner.AssignOrgs(original.Code, replacement.Code);
        await work.SaveChanges();

        using var editing = RootService.CreateScope();
        var pending = editing.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var actor = (CurrentUser)editing.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var writer = actor.Change(owner.Id);
        actor._claimsIdentity = new(owner.OrgCodes.Select(x => new System.Security.Claims.Claim(GeexClaimType._Org, x)), "Test");
        var error = await Record.ExceptionAsync(async () =>
        {
            if (template)
                pending.Create(new CreateApprovalFlowTemplateRequest
                {
                    Name = code, Description = "Review", Organization = selected,
                    ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = owner.Id }]
                });
            else
                pending.Create(new CreateApprovalFlowRequest
                {
                    Name = code, Description = "Review", Organization = selected,
                    Nodes = [new() { Name = "Review", AuditUserId = owner.Id }]
                });
            await pending.SaveChanges();
        });
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = saved.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        Assert.False(saved.Query<ApprovalFlowTemplate>().Any(x => x.Name == code && x.OrgCode == replacement.Code));
        Assert.False(saved.Query<ApprovalFlow>().Any(x => x.Name == code && x.OrgCode == replacement.Code));
        var conflict = Assert.IsType<WriteConflictException>(error);
        Assert.Equal(GeexExceptionType.Conflict.Value, conflict.ExceptionCode);
        Assert.Equal(WriteConflictReason.SelectionChanged, conflict.Reason);
    }

    [Fact]
    public async Task Pending_template_cannot_follow_a_reused_organization_code()
    {
        var code = "org_" + ObjectId.GenerateNewId();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = await work.Request(CreateOrgRequest.New(code, "原组织", OrgTypeEnum.Default));
        var owner = work.Create(new CreateUserRequest { Username = code, Password = "Password123!", Organizations = [new(original.Id, code)] });
        await work.SaveChanges();
        using var editing = RootService.CreateScope();
        var pending = editing.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var actor = (CurrentUser)editing.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var writer = actor.Change(owner.Id);
        actor._claimsIdentity = new([new(GeexClaimType._Org, code)], "Test");
        var template = pending.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Review", Description = "Review", Organization = new(original.Id, code),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = owner.Id }]
        });
        original.SetCode(code + "_renamed");
        await work.SaveChanges();
        await work.Request(CreateOrgRequest.New(code, "新组织", OrgTypeEnum.Default));
        await work.SaveChanges();

        await Assert.ThrowsAsync<global::MongoDB.Entities.Exceptions.RevisionConflictException>(() => pending.SaveChanges());
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = saved.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        Assert.False(saved.Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id));
    }

    [Fact]
    public async Task Reusing_org_code_keeps_each_pending_template_with_its_original_organization()
    {
        var code = "reuse_" + ObjectId.GenerateNewId();
        var renamed = code + "_renamed";
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = await work.Request(CreateOrgRequest.New(code, "原组织", OrgTypeEnum.Default));
        var owner = work.Create(new CreateUserRequest { Username = code, Password = "Password123!", Organizations = [new(original.Id, code)] });
        var actor = (CurrentUser)scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var writer = actor.Change(owner.Id);
        actor._claimsIdentity = new([new(GeexClaimType._Org, code)], "Test");
        var before = work.Create(Template("改码前", original.Id));
        var firstFlow = work.Create(before);
        original.SetCode(renamed);
        Assert.Equal(renamed, before.OrgCode);
        Assert.Equal(renamed, firstFlow.OrgCode);
        var replacement = await work.Request(CreateOrgRequest.New(code, "新组织", OrgTypeEnum.Default));
        owner.AssignOrgs(renamed, code);
        var after = work.Create(Template("改码后", replacement.Id));
        var secondFlow = work.Create(after);
        Assert.Equal(code, after.OrgCode);
        Assert.Equal(code, secondFlow.OrgCode);
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = saved.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        Assert.Equal(renamed, saved.Query<IOrg>().Single(x => x.Id == original.Id).Code);
        Assert.Equal(code, saved.Query<IOrg>().Single(x => x.Id == replacement.Id).Code);
        Assert.Equal(renamed, saved.Query<ApprovalFlowTemplate>().Single(x => x.Id == before.Id).OrgCode);
        Assert.Equal(code, saved.Query<ApprovalFlowTemplate>().Single(x => x.Id == after.Id).OrgCode);
        Assert.Equal(renamed, saved.Query<ApprovalFlow>().Single(x => x.Id == firstFlow.Id).OrgCode);
        Assert.Equal(code, saved.Query<ApprovalFlow>().Single(x => x.Id == secondFlow.Id).OrgCode);

        CreateApprovalFlowTemplateRequest Template(string name, string orgId) => new()
        {
            Name = name, Description = "Review", Organization = new(orgId, code),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = owner.Id }]
        };
    }

    [Fact]
    public void Recode_without_transaction_support_fails_before_changing_the_tree_or_references()
    {
        var code = "standalone_" + ObjectId.GenerateNewId();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = false;
        var root = work.Attach(new Org(code, "原组织"));
        var child = work.Attach(new Org(code + ".child", "原分部"));
        var record = work.Attach(new FlowSubmitTestEntity { OrgCode = child.Code });

        var error = Assert.Throws<InvalidOperationException>(() => root.SetCode(code + "_renamed"));
        Assert.Contains("事务", error.Message);
        Assert.Equal(code, root.Code);
        Assert.Equal(code + ".child", child.Code);
        Assert.Equal(code + ".child", record.OrgCode);
        Assert.Empty(work.DbContext.DomainEvents.OfType<OrgCodeChangedEvent>());
    }

    [Fact]
    public async Task Moving_then_recoding_a_subtree_keeps_reused_codes_and_explicit_reassignments_separate()
    {
        var code = "branch_" + ObjectId.GenerateNewId();
        var parent = code + "_parent";
        var moved = parent + "." + code;
        var final = code + "_final";
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var destination = work.Attach(new Org(parent, "上级"));
        var original = work.Attach(new Org(code, "原组织"));
        work.Attach(new Org(code + ".child", "原分部"));
        var branch = work.Attach(new FlowSubmitTestEntity { OrgCode = code + ".child" });
        var reassigned = work.Attach(new FlowSubmitTestEntity { OrgCode = code });
        original.MoveToParent(new(original.Id, original.Revision, new OrganizationReference(destination.Id, parent)));
        Assert.Equal(moved + ".child", branch.OrgCode);
        Assert.Equal(moved, reassigned.OrgCode);
        await work.Request(CreateOrgRequest.New(code, "新组织", OrgTypeEnum.Default));
        await work.Request(CreateOrgRequest.New(code + ".child", "新分部", OrgTypeEnum.Default));
        reassigned.OrgCode = code;
        var first = work.Attach(new FlowSubmitTestEntity { OrgCode = code + ".child" });
        original.SetCode(final);
        Assert.Equal(final + ".child", branch.OrgCode);
        await work.Request(CreateOrgRequest.New(moved, "另一组织", OrgTypeEnum.Default));
        var second = work.Attach(new FlowSubmitTestEntity { OrgCode = moved });
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = saved.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        var records = saved.Query<FlowSubmitTestEntity>();
        Assert.Equal(final + ".child", records.Single(x => x.Id == branch.Id).OrgCode);
        Assert.Equal(code, records.Single(x => x.Id == reassigned.Id).OrgCode);
        Assert.Equal(code + ".child", records.Single(x => x.Id == first.Id).OrgCode);
        Assert.Equal(moved, records.Single(x => x.Id == second.Id).OrgCode);
    }

    [Fact]
    public async Task Recode_of_a_stored_reference_rolls_back_with_the_owning_transaction()
    {
        var code = "rollback_" + ObjectId.GenerateNewId();
        var renamed = code + "_renamed";
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = work.Attach(new Org(code, "原组织"));
        var record = work.Attach(new FlowSubmitTestEntity { OrgCode = code });
        await work.SaveChanges();

        using (var edit = RootService.CreateScope())
        {
            var update = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await using var transaction = update.StartExplicitTransaction();
            update.Query<IOrg>().Single(x => x.Id == original.Id).SetCode(renamed);
            using var visible = update.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
            Assert.Equal(renamed, update.Query<FlowSubmitTestEntity>().Single(x => x.Id == record.Id).OrgCode);
            await update.SaveChanges();
            Assert.True(update.DbContext.Session.IsInTransaction);
        }

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var all = saved.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        Assert.Equal(code, saved.Query<IOrg>().Single(x => x.Id == original.Id).Code);
        Assert.Equal(code, saved.Query<FlowSubmitTestEntity>().Single(x => x.Id == record.Id).OrgCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_after_org_code_reuse_only_checks_the_current_owner(bool referenceOriginal)
    {
        var code = "delete_" + ObjectId.GenerateNewId();
        var renamed = code + "_renamed";
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = await work.Request(CreateOrgRequest.New(code, "原组织", OrgTypeEnum.Default));
        var record = referenceOriginal ? work.Attach(new FlowSubmitTestEntity { OrgCode = code }) : null;
        original.SetCode(renamed);
        var replacement = await work.Request(CreateOrgRequest.New(code, "新组织", OrgTypeEnum.Default));
        record ??= work.Attach(new FlowSubmitTestEntity { OrgCode = code });
        var referenced = referenceOriginal ? original : replacement;
        var empty = referenceOriginal ? replacement : original;
        var error = await Assert.ThrowsAsync<BusinessException>(() => referenced.DeleteAsync());
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
        await empty.DeleteAsync();
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = saved.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        Assert.False(saved.Query<IOrg>().Any(x => x.Id == empty.Id));
        var expected = referenceOriginal ? renamed : code;
        Assert.Equal(expected, saved.Query<IOrg>().Single(x => x.Id == referenced.Id).Code);
        Assert.Equal(expected, saved.Query<FlowSubmitTestEntity>().Single(x => x.Id == record.Id).OrgCode);
    }
}
