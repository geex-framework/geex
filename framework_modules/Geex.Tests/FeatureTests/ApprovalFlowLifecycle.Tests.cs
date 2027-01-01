using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Core.Migrations;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.ApprovalFlows.Gql;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.MultiTenant;
using Geex.Storage;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using Volo.Abp;

namespace Geex.Tests.FeatureTests;

public sealed class UnscopedOrgRecord : Entity<UnscopedOrgRecord>, IOrgFilteredEntity
{
    public string? OrgCode { get; set; }
}

public sealed partial class ApprovalFlowLifecycleTests(ExtensionTestApplicationFactory factory) : ExtensionTestsBase(factory)
{
    [Theory]
    [InlineData("template")]
    [InlineData("business")]
    [InlineData("unscoped")]
    [InlineData("foreign")]
    [InlineData("pending")]
    [InlineData("renamed")]
    [InlineData("memberBeforeRename")]
    public async Task Deleting_org_tree_respects_references_outside_the_callers_view(string kind)
    {
        var tenant = "delete_" + ObjectId.GenerateNewId();
        var child = tenant + ".child";
        using var setup = RootService.CreateScope();
        using var origin = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var parent = work.Attach(new Org(tenant, "Root"));
        var descendant = work.Attach(new Org(child, "Child"));
        work.Attach(new FlowSubmitTestEntity { OrgCode = tenant + ".children" });
        if (kind is "business" or "renamed") work.Attach(new FlowSubmitTestEntity { OrgCode = child });
        if (kind == "memberBeforeRename")
            work.Create(new CreateUserRequest { Username = tenant, Password = "Password123!", Organizations = [new(descendant.Id, child)] });
        if (kind == "unscoped") work.Attach(new UnscopedOrgRecord { OrgCode = child });
        if (kind == "foreign")
        {
            using var other = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant + "_other");
            work.Attach(new FlowSubmitTestEntity { OrgCode = child });
        }
        await work.SaveChanges();
        string? templateId = null;
        if (kind == "template")
        {
            var owner = work.Create(new CreateUserRequest { Username = tenant, Password = "Password123!", Organizations = [new(descendant.Id, child)] });
            await work.SaveChanges();
            var actor = (CurrentUser)setup.ServiceProvider.GetRequiredService<ICurrentUser>();
            using var writer = actor.Change(owner.Id);
            actor._claimsIdentity = new([new(GeexClaimType._Tenant, tenant), new(GeexClaimType._Org, child)], "Test");
            templateId = work.Create(new CreateApprovalFlowTemplateRequest
            {
                Name = tenant, Description = "Review", Organization = new(descendant.Id, child),
                ApprovalFlowNodeTemplates = [new ApprovalFlowNodeTemplateData { Name = "Review", AuditUserId = owner.Id }]
            }).Id;
            await work.SaveChanges();
            owner.AssignOrgs([]);
            await work.SaveChanges();
        }

        using (var edit = RootService.CreateScope())
        using (edit.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
        {
            var update = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var withoutTenantFilter = update.DbContext.DisableDataFilters(typeof(ITenantFilteredEntity));
            if (kind == "pending") update.Attach(new FlowSubmitTestEntity { OrgCode = child });
            var root = update.Query<Org>().Single(x => x.Id == parent.Id);
            if (kind is "renamed" or "memberBeforeRename")
            {
                root.SetCode("moved");
                root.SetCode("final");
            }
            if (kind == "foreign") await root.DeleteAsync();
            else
            {
                var error = await Assert.ThrowsAsync<BusinessException>(() => root.DeleteAsync());
                Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
            }
            var filters = update.DbContext.DataFilters.Keys;
            Assert.Contains(typeof(IOrgFilteredEntity), filters);
            await update.SaveChanges();
            await TestExtensions.WriteBusinessEvidence(nameof(Deleting_org_tree_respects_references_outside_the_callers_view),
                new { kind, parentId = parent.Id, childId = descendant.Id, filters = filters.Select(t => t.FullName) });
        }

        using var read = RootService.CreateScope();
        var source = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var unfiltered = source.DbContext.DisableAllDataFilters();
        Assert.Equal(kind == "foreign" ? 0 : 2,
            source.Query<Org>().Count(x => x.Id == parent.Id || x.Id == descendant.Id));
        if (kind == "renamed")
            Assert.Contains(source.Query<FlowSubmitTestEntity>(), x => x.TenantCode == tenant && x.OrgCode == "final.child");
        if (kind == "memberBeforeRename")
            Assert.Equal("final.child", Assert.Single(source.Query<IUser>().Single(x => x.Username == tenant).OrgCodes));
        if (templateId != null)
            Assert.Equal(child, source.Query<ApprovalFlowTemplate>().Single(x => x.Id == templateId).OrgCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unsafe_reference_aborts_recode_and_preserves_the_entire_tree(bool missingTenant)
    {
        var code = "block_" + ObjectId.GenerateNewId();
        var child = code + ".child";
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var parent = work.Attach(new Org(code, code));
        var descendant = work.Attach(new Org(child, child));
        var member = work.Create(new CreateUserRequest { Username = code, Password = "Password123!", Organizations = [new(parent.Id, code)] });
        var business = work.Attach(new FlowSubmitTestEntity { OrgCode = code });
        if (missingTenant) work.Attach(new UnscopedOrgRecord { OrgCode = child });
        else work.Attach(new FixedOrgRecord { OrgCode = child });
        await work.SaveChanges();

        var added = code + ".branch";
        using (var edit = RootService.CreateScope())
        {
            var update = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await using var transaction = update.StartExplicitTransaction();
            await update.Request(CreateOrgRequest.New(added, "新增分部", OrgTypeEnum.Default));
            Assert.Contains(added, update.Query<IUser>().Single(x => x.Id == member.Id).OrgCodes);
            await update.SaveChanges();
            var root = update.Query<Org>().Single(x => x.Id == parent.Id);
            var error = Assert.Throws<BusinessException>(() => root.SetCode(code + "_new"));
            Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
            Assert.Contains(missingTenant ? nameof(UnscopedOrgRecord) : nameof(FixedOrgRecord), error.Message);
            var filters = update.DbContext.DataFilters.Keys;
            Assert.Contains(typeof(IOrgFilteredEntity), filters);
            Assert.False(update.DbContext.Session.IsInTransaction);
            await Assert.ThrowsAsync<InvalidOperationException>(() => update.SaveChanges());
            await TestExtensions.WriteBusinessEvidence(nameof(Unsafe_reference_aborts_recode_and_preserves_the_entire_tree),
                new { missingTenant, parentId = parent.Id, childId = descendant.Id, filters = filters.Select(t => t.FullName) });
        }

        using var read = RootService.CreateScope();
        var source = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var unfiltered = source.DbContext.DisableAllDataFilters();
        Assert.Equal(code, source.Query<Org>().Single(x => x.Id == parent.Id).Code);
        Assert.Equal(child, source.Query<Org>().Single(x => x.Id == descendant.Id).Code);
        Assert.False(source.Query<Org>().Any(x => x.Code == added));
        Assert.Equal(code, Assert.Single(source.Query<IUser>().Single(x => x.Id == member.Id).OrgCodes));
        Assert.Equal(code, source.Query<FlowSubmitTestEntity>().Single(x => x.Id == business.Id).OrgCode);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, true, true)]
    [InlineData("root.renamed", false, false)]
    public async Task Identity_discovers_org_references_and_preserves_member_access_after_move_or_recode(
        string? renameTo, bool switchTenant, bool disableTenantFilter)
    {
        var tenant = "move_" + ObjectId.GenerateNewId();
        const string oldCode = "root.a.child";
        var newParentCode = renameTo ?? "root.b.a";
        var newCode = newParentCode + ".child";
        using var setup = RootService.CreateScope();
        using var origin = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        foreach (var code in new[] { "root", "root.a", oldCode, "root.b" })
            work.Attach(new Org(code, code));
        var owner = work.Create(new CreateUserRequest { Username = tenant, Password = "Password123!", Organizations = [new(work.Query<Org>().Single(x => x.Code == oldCode).Id, oldCode)] });
        var business = work.Attach(new FlowSubmitTestEntity { OrgCode = "root.a" });
        var sibling = work.Attach(new FlowSubmitTestEntity { OrgCode = "root.ab" });
        await work.SaveChanges();
        var actor = (CurrentUser)setup.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var writer = actor.Change(owner.Id);
        actor._claimsIdentity = new([new(GeexClaimType._Tenant, tenant), new(GeexClaimType._Org, oldCode)], "Test");
        var template = work.Create(Definition(oldCode));
        var shared = work.Create(Definition(null));
        await work.SaveChanges();
        var flow = await new ApprovalFlowMutation(work).CreateApprovalFlow(new CreateApprovalFlowRequest
        {
            RequestNo = Guid.NewGuid().ToString(), Name = tenant, TemplateId = template.Id, TemplateRevision = template.Revision,
            Nodes = [new ApprovalFlowNodeData { Id = template.Nodes.Single().Id, Name = "Review" }]
        });
        await work.SaveChanges();
        using var clientTenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenant);
        using var client = UserClient(tenant);
        await AssertMemberAccess(oldCode);

        using (var other = RootService.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant + "2"))
        {
            var foreign = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
            foreign.Attach(new FlowSubmitTestEntity { OrgCode = "root.a" });
            await foreign.SaveChanges();
        }
        using (var edit = RootService.CreateScope())
        using (edit.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
        {
            var update = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var withoutTenantFilter = disableTenantFilter ? update.DbContext.DisableDataFilters(typeof(ITenantFilteredEntity)) : null;
            Assert.False(update.Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id));
            var parent = update.Query<Org>().InTenant(tenant).Single(x => x.Code == "root.a");
            if (renameTo is null)
            {
                var target = update.Query<Org>().InTenant(tenant).Single(x => x.Code == "root.b");
                parent.MoveToParent(new(parent.Id, parent.Revision, new OrganizationReference(target.Id, target.Code)));
            }
            else
                parent.SetCode(renameTo);
            using (update.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity)))
            {
                Assert.Equal(newCode, update.Query<ApprovalFlowTemplate>().Single(x => x.Id == template.Id).OrgCode);
                Assert.Equal(newCode, update.Query<ApprovalFlow>().Single(x => x.Id == flow.Id).OrgCode);
            }
            var ambient = edit.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (switchTenant ? ambient.Change(tenant + "2") : null)
            {
                await update.SaveChanges();
                Assert.Equal(switchTenant ? tenant + "2" : tenant, ambient.Code);
            }
            Assert.False(update.Query<FlowSubmitTestEntity>().Any(x => x.Id == business.Id));
        }

        await AssertMemberAccess(newCode);
        using var read = RootService.CreateScope();
        var source = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var unfiltered = source.DbContext.DisableAllDataFilters();
        var saved = source.Query<IUser>().Single(x => x.Id == owner.Id);
        Assert.Equal(newCode, Assert.Single(saved.OrgCodes));
        var savedFlow = source.Query<ApprovalFlow>().Single(x => x.Id == flow.Id);
        Assert.Equal(ApprovalFlowStatus.Processing, savedFlow.Status);
        Assert.Equal(newCode, savedFlow.OrgCode);
        Assert.Equal(newCode, source.Query<ApprovalFlowTemplate>().Single(x => x.Id == template.Id).OrgCode);
        Assert.Null(source.Query<ApprovalFlowTemplate>().Single(x => x.Id == shared.Id).OrgCode);
        Assert.Equal(newParentCode, source.Query<FlowSubmitTestEntity>().Single(x => x.Id == business.Id).OrgCode);
        Assert.Equal("root.ab", source.Query<FlowSubmitTestEntity>().Single(x => x.Id == sibling.Id).OrgCode);
        Assert.Equal("root.a", source.Query<FlowSubmitTestEntity>().Single(x => x.TenantCode == tenant + "2").OrgCode);

        async Task AssertMemberAccess(string code)
        {
            var result = await Execute(client, """
                query($template: String!, $flow: String!) {
                  approvalFlowTemplateById(id: $template) { id orgCode }
                  approvalFlowById(id: $flow) { id orgCode }
                }
                """, new { template = template.Id, flow = flow.Id }, HttpStatusCode.OK);
            Assert.Null(result["errors"]);
            Assert.Equal(template.Id, result["data"]!["approvalFlowTemplateById"]?["id"]?.GetValue<string>());
            Assert.Equal(flow.Id, result["data"]!["approvalFlowById"]?["id"]?.GetValue<string>());
            Assert.Equal(code, result["data"]!["approvalFlowTemplateById"]?["orgCode"]?.GetValue<string>());
            Assert.Equal(code, result["data"]!["approvalFlowById"]?["orgCode"]?.GetValue<string>());
        }

        CreateApprovalFlowTemplateRequest Definition(string? code) => new()
        {
            Name = tenant, Organization = code == null ? null : new(work.Query<Org>().Single(x => x.Code == code).Id, code), Description = "Review",
            ApprovalFlowNodeTemplates = [new ApprovalFlowNodeTemplateData { Name = "Review", AuditUserId = owner.Id }]
        };
    }

    [Fact]
    public async Task Carbon_copy_records_the_approver_nickname_in_the_recipient_notification()
    {
        var setup = await CreateFlow();
        using var actor = UserClient(setup.Approver);
        var result = await Execute(actor, CopyNode, new { nodeId = setup.NodeId, userIds = new[] { setup.CreatorId },
            revision = await ReadFlowRevision(actor, setup.FlowId) }, HttpStatusCode.OK);
        Assert.Null(result["errors"]);
        Assert.Equal(setup.NodeId, result["data"]!["carbonCopyApprovalFlowNode"]!["id"]!.GetValue<string>());

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        var approver = work.Query<IUser>().Single(x => x.Id == setup.ApproverId);
        var notification = work.Query<Message>().Single(x => x.Title.Contains(flow.Name) && x.Title.Contains("抄送"));
        Assert.Contains(setup.CreatorId, notification.ToUserIds);
        Assert.Contains($"审批人 {approver.Nickname} 抄送了", notification.Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retrying_the_first_reply_never_answers_a_later_question_for_the_same_user(bool legacy)
    {
        var setup = await CreateFlow();
        using var reviewer = UserClient(setup.Approver);
        using var recipient = UserClient(setup.Creator);
        const string ask = """
            mutation($node: String!, $user: String!, $message: String!, $revision: String!) {
              consultApprovalFlowNode(nodeId: $node, userId: $user, message: $message, revision: $revision) { consultations { id message } }
            }
            """;
        const string reply = """
            mutation($node: String!, $consultation: String!, $message: String!) {
              replyApprovalFlowNode(nodeId: $node, consultationId: $consultation, message: $message) { id }
            }
            """;
        async Task<string> Ask(string message)
        {
            var response = await Execute(reviewer, ask, new { node = setup.NodeId, user = setup.CreatorId, message, revision = await ReadFlowRevision(reviewer, setup.FlowId) });
            Assert.Null(response["errors"]);
            return (string)response["data"]!["consultApprovalFlowNode"]!["consultations"]!.AsArray().Last()!["id"]!;
        }

        void AssertConsultationCount(int expected)
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = work.DbContext.DisableAllDataFilters();
            var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
            var messages = work.Query<Message>().Where(x => x.Title.Contains(flow.Name) && x.Title.Contains("向您发起了征询")).ToList();
            Assert.Equal(expected, messages.Count);
            Assert.All(messages, item => Assert.Contains(setup.CreatorId, item.ToUserIds));
        }

        var before = await ReadFlowRevision(reviewer, setup.FlowId);
        var first = await Ask("C1");
        if (legacy)
        {
            using var seed = RootService.CreateScope();
            var rows = seed.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<ApprovalFlowNode>();
            await rows.UpdateOneAsync(x => x.Id == setup.NodeId, Builders<ApprovalFlowNode>.Update.Unset(x => x.Consultations));
            var state = await Execute(recipient,
                "query($id: String!) { approvalFlowById(id: $id) { activeNode { pendingConsultationId } } }",
                new { id = setup.FlowId });
            first = (string)state["data"]!["approvalFlowById"]!["activeNode"]!["pendingConsultationId"]!;
            Assert.Equal(setup.NodeId, first);
        }
        var original = new { node = setup.NodeId, consultation = first, message = "Reply to C1" };
        Assert.Null((await Execute(recipient, reply, original))["errors"]);
        var acceptedRevision = await ReadFlowRevision(recipient, setup.FlowId);
        Assert.Null((await Execute(recipient, reply, original))["errors"]);
        Assert.Equal(acceptedRevision, await ReadFlowRevision(recipient, setup.FlowId));
        var changedReply = await Execute(recipient, reply, new { node = setup.NodeId, consultation = first, message = "Changed" });
        Assert.Equal("SelectionChanged", (string?)changedReply["errors"]![0]!["extensions"]!["reason"]);
        var replay = await Execute(reviewer, ask, new { node = setup.NodeId, user = setup.CreatorId, message = "C1", revision = before });
        Assert.Equal("Conflict", (string?)replay["errors"]![0]!["extensions"]!["code"]);
        Assert.Equal(acceptedRevision, await ReadFlowRevision(reviewer, setup.FlowId));
        AssertConsultationCount(1);
        var second = await Ask("C1");
        AssertConsultationCount(2);
        Assert.NotEqual(first, second);
        Assert.Null((await Execute(recipient, reply, original))["errors"]);

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
        if (legacy)
            Assert.DoesNotContain(node.Consultations, x => x.Id == first);
        else
            Assert.Equal(original.message, node.Consultations.Single(x => x.Id == first).Reply);
        var pending = node.Consultations.Single(x => x.Id == second);
        Assert.Null(pending.Reply);
        Assert.Null(pending.RepliedAt);
        Assert.True(node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Consulting));
        var answer = Assert.Single(node.ChatLogs, x => x.LogType == ApprovalFlowNodeLogType.ConsultChat);
        Assert.Equal(setup.CreatorId, answer.FromUserId);
        Assert.Equal(original.message, answer.Message);
        var name = node.ApprovalFlow.Value.Name;
        var notice = work.Query<Message>().Single(x => x.Title.Contains(name) && x.Title.Contains("征询意见已回复"));
        Assert.Equal(setup.FlowId, notice.Meta?["ApprovalFlowId"]?.GetValue<string>());
        Assert.Equal(setup.ApproverId, Assert.Single(notice.ToUserIds));
        var otherUser = await Execute(reviewer, reply, original);
        Assert.Equal("SelectionChanged", (string?)otherUser["errors"]![0]!["extensions"]!["reason"]);

        var changed = await Execute(recipient, reply, new { node = setup.NodeId, consultation = first, message = "Changed" });
        Assert.Equal("SelectionChanged", (string?)changed["errors"]![0]!["extensions"]!["reason"]);
        var detail = await Execute(recipient,
            "query($id: String!) { approvalFlowById(id: $id) { activeNode { pendingConsultationId } } }",
            new { id = setup.FlowId });
        Assert.Equal(second, (string?)detail["data"]!["approvalFlowById"]!["activeNode"]!["pendingConsultationId"]);
        Assert.Null((await Execute(recipient, reply,
            new { node = setup.NodeId, consultation = second, message = "Reply to C2" }))["errors"]);

        // 模拟原受询人不再属于流程所在组织. 旧回执和现行征询均不能返回此节点.
        await work.DbContext.Collection<ApprovalFlow>().UpdateOneAsync(x => x.Id == setup.FlowId,
            Builders<ApprovalFlow>.Update.Set(x => x.OrgCode, "outside_" + ObjectId.GenerateNewId()));
        var hidden = await Execute(recipient, "query($id: String!) { approvalFlowById(id: $id) { id } }",
            new { id = setup.FlowId });
        Assert.Null(hidden["data"]?["approvalFlowById"]);
        var denied = await Execute(recipient, reply, original);
        Assert.NotNull(denied["errors"]);
        Assert.Null(denied["data"]?["replyApprovalFlowNode"]);
    }

    private const string ApproveNode = """
        mutation($request: ApproveApprovalFlowNodeRequest!) {
          approveApprovalFlowNode(request: $request) { id }
        }
        """;

    private const string SaveNodeDraft = """
        mutation($nodeId: String!, $revision: String!, $key: String!) {
          saveApprovalFlowNodeForm(nodeId: $nodeId, revision: $revision, values: [{key: $key, values: ["Draft B"]}]) { id }
        }
        """;

    private const string WithdrawNode = """
        mutation($nodeId: String!, $revision: String!) {
          withdrawApprovalFlowNode(nodeId: $nodeId, revision: $revision) { id }
        }
        """;

    private static async Task<(int Views, int Edits, int Withdrawals)> ReadDraftLogCounts(
        GeexDbContext db, string previous, string next)
    {
        var logs = await db.Collection<ApprovalFlowNodeLog>()
            .Find(x => x.ApprovalFlowNodeId == next || x.ApprovalFlowNodeId == previous).ToListAsync();
        return (
            logs.Count(x => x.ApprovalFlowNodeId == next && x.LogType == ApprovalFlowNodeLogType.View),
            logs.Count(x => x.ApprovalFlowNodeId == next && x.LogType == ApprovalFlowNodeLogType.Edit),
            logs.Count(x => x.ApprovalFlowNodeId == previous && x.LogType == ApprovalFlowNodeLogType.Withdraw));
    }

    private static async Task<string> ReadFlowRevision(HttpClient viewer, string flowId)
    {
        var detail = await Execute(viewer, "query($id: String!) { approvalFlowById(id: $id) { id revision } }", new { id = flowId });
        Assert.Null(detail["errors"]);
        var flow = detail["data"]!["approvalFlowById"]!;
        Assert.Equal(flowId, (string?)flow["id"]);
        return flow["revision"]!.GetValue<string>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stale_form_save_cannot_overwrite_a_newer_edit_or_append_a_log(bool nodeForm)
    {
        var setup = await CreateFlow(withDraft: true, withEditableField: true);
        using var editor = UserClient(nodeForm ? setup.Approver : setup.Creator);
        var revision = await ReadFlowRevision(editor, setup.FlowId);
        var mutation = nodeForm
            ? """mutation($id: String!, $revision: String!, $value: String!) { saveApprovalFlowNodeForm(nodeId: $id, revision: $revision, values: [{key: "reason", values: [$value]}]) { id } }"""
            : """mutation($id: String!, $revision: String!, $value: String!) { saveApprovalFlowForm(id: $id, revision: $revision, values: [{key: "amount", values: [$value]}]) { id } }""";
        object Input(string value) => new { id = nodeForm ? setup.NodeId : setup.FlowId, revision, value };
        Assert.Null((await Execute(editor, mutation, Input("300")))["errors"]);
        var latest = await ReadFlowRevision(editor, setup.FlowId);
        Assert.NotEqual(revision, latest);
        var rejected = await Execute(editor, mutation, Input("100"), HttpStatusCode.Conflict);
        Assert.Equal("Conflict", Assert.Single(rejected["errors"]!.AsArray())!["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal(latest, await ReadFlowRevision(editor, setup.FlowId));

        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var values = nodeForm
            ? (await db.Collection<ApprovalFlowNode>().Find(n => n.Id == setup.NodeId).SingleAsync()).FormValues
            : (await db.Collection<ApprovalFlow>().Find(f => f.Id == setup.FlowId).SingleAsync()).FormValues;
        Assert.Equal("300", Assert.Single(Assert.Single(values).Values));
        Assert.Single(await db.Collection<ApprovalFlowNodeLog>()
            .Find(l => l.ApprovalFlowNodeId == setup.NodeId && l.LogType == ApprovalFlowNodeLogType.Edit).ToListAsync());
    }

    [Theory]
    [InlineData("form")]
    [InlineData("copy")]
    [InlineData("node")]
    public async Task Approval_requires_another_review_after_the_flow_changes(string change)
    {
        var setup = await CreateFlow(withDraft: true, withEditableField: true);
        using var creator = UserClient(setup.Creator);
        using var approver = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(approver, setup.FlowId);
        var update = change switch
        {
            "form" => await Execute(creator, """
                mutation($id: String!, $revision: String!) { saveApprovalFlowForm(id: $id, revision: $revision, values: [{key: "amount", values: ["200"]}]) { id } }
                """, new { id = setup.FlowId, revision }),
            "copy" => await Execute(approver, CopyNode, new { nodeId = setup.NodeId, userIds = new[] { setup.CreatorId }, revision }),
            "node" => await Execute(approver, """
                mutation($node: String!, $revision: String!) { saveApprovalFlowNodeForm(nodeId: $node, revision: $revision, values: [{key: "reason", values: ["Edited"]}]) { id } }
                """, new { node = setup.NodeId, revision }),
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        Assert.Null(update["errors"]);
        object Variables(string reviewed) => new { request = new { nodeId = setup.NodeId, revision = reviewed,
            message = "OK", values = new[] { new { key = "reason", values = new[] { "Final" } } } } };
        var rejected = await Execute(approver, ApproveNode, Variables(revision), HttpStatusCode.Conflict);
        Assert.Null(rejected["data"]);
        Assert.Equal("Conflict", Assert.Single(rejected["errors"]!.AsArray())!["extensions"]!["code"]!.GetValue<string>());

        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var flows = db.Collection<ApprovalFlow>();
        var nodes = db.Collection<ApprovalFlowNode>();
        var logs = db.Collection<ApprovalFlowNodeLog>();
        var pending = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(ApprovalFlowStatus.Processing, pending.Status);
        Assert.Equal(change == "form" ? "200" : "100", Assert.Single(Assert.Single(pending.FormValues).Values));
        var node = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Equal(change == "node" ? "Edited" : "Draft", Assert.Single(Assert.Single(node.FormValues).Values));
        if (change == "copy") Assert.Equal(setup.CreatorId, Assert.Single(node.CarbonCopyUserIds));
        Assert.False(node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved));
        Assert.False(await logs.Find(x => x.ApprovalFlowNodeId == setup.NodeId && x.LogType == ApprovalFlowNodeLogType.Approve).AnyAsync());

        var reviewed = await ReadFlowRevision(approver, setup.FlowId);
        Assert.NotEqual(revision, reviewed);
        var accepted = await Execute(approver, ApproveNode, Variables(reviewed));
        Assert.Null(accepted["errors"]);
        Assert.Equal(ApprovalFlowStatus.Finished, (await flows.Find(x => x.Id == setup.FlowId).SingleAsync()).Status);
        var completed = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Equal("Final", Assert.Single(Assert.Single(completed.FormValues).Values));
        Assert.Single(await logs.Find(x => x.ApprovalFlowNodeId == setup.NodeId && x.LogType == ApprovalFlowNodeLogType.Approve).ToListAsync());
    }

    [Fact]
    public async Task Approval_without_a_flow_revision_is_rejected_before_the_node_changes()
    {
        var setup = await CreateFlow();
        using var approver = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(approver, setup.FlowId);
        var body = await Execute(approver, ApproveNode, new { request = new { nodeId = setup.NodeId, message = "OK" } });
        Assert.Equal("revision", body["errors"]![0]!["path"]![1]!.GetValue<string>());
        Assert.Equal(revision, await ReadFlowRevision(approver, setup.FlowId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approval_commits_the_final_form_once_without_an_extra_draft_log(bool replace)
    {
        var setup = await CreateFlow(withDraft: true);
        using var actor = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(actor, setup.FlowId);
        object request = replace
            ? new { nodeId = setup.NodeId, revision, message = "OK", values = new[] { new { key = "reason", values = new[] { "Final" } } } }
            : new { nodeId = setup.NodeId, revision, message = "OK" };
        var body = await Execute(actor, ApproveNode, new { request });
        Assert.Null(body["errors"]);
        Assert.Equal(setup.NodeId, body["data"]!["approveApprovalFlowNode"]!["id"]!.GetValue<string>());

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
        Assert.Equal(replace ? "Final" : "Draft", Assert.Single(Assert.Single(node.FormValues).Values));
        Assert.True(node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved));
        Assert.Equal(ApprovalFlowStatus.Finished, node.ApprovalFlow.Value.Status);
        Assert.Single(node.ChatLogs.Where(log => log.LogType == ApprovalFlowNodeLogType.Approve));
        Assert.Empty(node.ChatLogs.Where(log => log.LogType == ApprovalFlowNodeLogType.Edit));
    }

    [Theory]
    [InlineData("null", false, "节点表单不能为 null, 清空请传 [].")]
    [InlineData("[]", false, "请填写 Reason.")]
    [InlineData("[{\"key\":\"reason\",\"values\":[\"Final\"]}]", true, "不满足审批条件.")]
    public async Task Failed_approval_preserves_the_draft_revisions_and_logs(string values, bool rejectAtFinish, string message)
    {
        var setup = await CreateFlow(associated: rejectAtFinish, withDraft: true);
        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var nodes = db.Collection<ApprovalFlowNode>();
        var flows = db.Collection<ApprovalFlow>();
        var beforeNode = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        var beforeFlow = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        if (rejectAtFinish)
        {
            // 关联对象已撤回, 终审回调应在流程已申请状态变更后拒绝审批.
            var withdrawn = await db.Collection<LifecycleApprovalEntity>().UpdateOneAsync(x => x.Id == setup.EntityId,
                Builders<LifecycleApprovalEntity>.Update.Set(x => x.ApproveStatus, ApproveStatus.Default));
            Assert.Equal(1, withdrawn.ModifiedCount);
        }

        using var actor = UserClient(setup.Approver);
        var body = await Execute(actor, ApproveNode, new { request = new { nodeId = setup.NodeId, revision = beforeFlow.Revision, message = "OK", values = JsonNode.Parse(values) } });
        var error = Assert.Single(body["errors"]!.AsArray());
        Assert.Equal(Geex.Validation.ValidateRule.ValidationErrorCode, error!["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal(message, error["message"]!.GetValue<string>());

        var node = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        var flow = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(beforeNode.Revision, node.Revision);
        Assert.Equal(beforeFlow.Revision, flow.Revision);
        Assert.Equal("Draft", Assert.Single(Assert.Single(node.FormValues).Values));
        Assert.Equal(beforeNode.NodeStatus, node.NodeStatus);
        Assert.Equal(ApprovalFlowStatus.Processing, flow.Status);
        Assert.False(await db.Collection<ApprovalFlowNodeLog>().Find(x => x.ApprovalFlowNodeId == setup.NodeId &&
            (x.LogType == ApprovalFlowNodeLogType.Approve || x.LogType == ApprovalFlowNodeLogType.Edit)).AnyAsync());
    }

    private const string EditFlow = "mutation($request: EditApprovalFlowRequest!) { editApprovalFlow(request: $request) { id } }";

    private static object EditFlowVariables(Setup setup, string? revision)
    {
        var request = new Dictionary<string, object>
        {
            ["id"] = setup.FlowId, ["name"] = "Renamed", ["description"] = "",
            ["nodes"] = new[] { new { id = setup.NodeId, index = 0, name = "Review",
                auditUserId = setup.ApproverId, carbonCopyUserIds = Array.Empty<string>() } },
        };
        if (revision != null) request["revision"] = revision;
        return new { request };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Flow_edit_cannot_overwrite_a_later_carbon_copy(bool supplyRevision)
    {
        var setup = await CreateFlow();
        using var creator = UserClient(setup.Creator);
        using var approver = UserClient(setup.Approver);
        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var before = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        var edit = EditFlowVariables(setup, supplyRevision ? before.Revision : null);
        var copied = await Execute(approver, CopyNode,
            new { nodeId = setup.NodeId, userIds = new[] { setup.CreatorId }, revision = before.Revision });
        Assert.Null(copied["errors"]);

        var rejected = await Execute(creator, EditFlow, edit, supplyRevision ? HttpStatusCode.Conflict : null);
        Assert.NotNull(rejected["errors"]);
        if (supplyRevision)
            Assert.Equal("Conflict", rejected["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        else
            Assert.Equal("revision", rejected["errors"]![0]!["path"]![1]!.GetValue<string>());
        var persisted = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(before.Name, persisted.Name);
        Assert.NotEqual(before.Revision, persisted.Revision);
        var node = await db.Collection<ApprovalFlowNode>().Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Equal(setup.CreatorId, Assert.Single(node.CarbonCopyUserIds));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edit_rejects_a_different_target_even_when_revisions_match(bool emptyRevision)
    {
        var setup = await CreateFlow();
        using var read = RootService.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var flows = db.Collection<ApprovalFlow>();
        var nodes = db.Collection<ApprovalFlowNode>();
        if (emptyRevision)
        {
            var changed = await flows.UpdateOneAsync(x => x.Id == setup.FlowId,
                Builders<ApprovalFlow>.Update.Set(x => x.Revision, ""));
            Assert.Equal(1, changed.ModifiedCount);
        }
        var original = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        var originalNode = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        var request = new EditApprovalFlowRequest
        {
            Id = ObjectId.GenerateNewId().ToString(), Revision = original.Revision,
            Name = "Renamed", Description = "Updated",
            Nodes = [new() { Id = setup.NodeId, Index = 0, Name = "Updated review", AuditUserId = setup.ApproverId }]
        };

        using var scope = RootService.CreateScope();
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.CreatorId);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        Assert.True(flow.CanEdit);
        Assert.NotEqual(flow.Id, request.Id);
        Assert.Equal(emptyRevision, flow.Revision.Length == 0);
        Assert.Equal(flow.Revision, request.Revision);
        var error = Assert.Throws<UserFriendlyException>(() => flow.Edit(request));
        Assert.Equal("审批流程与编辑对象不一致.", error.Message);
        Assert.Equal(original.Name, flow.Name);
        Assert.Equal(original.Description, flow.Description);
        Assert.Equal(originalNode.Name, flow.ActiveNode!.Name);

        var writes = await work.SaveChanges();
        var saved = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        var savedNode = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        await TestExtensions.WriteBusinessEvidence(nameof(Edit_rejects_a_different_target_even_when_revisions_match), new
        {
            emptyRevision, setup.FlowId, setup.NodeId, requestId = request.Id, request.Revision,
            writes.InsertedCount, writes.ModifiedCount, writes.DeletedCount,
            savedRevision = saved.Revision, nodeRevision = originalNode.Revision, savedNodeRevision = savedNode.Revision
        });
        Assert.Equal(0, writes.InsertedCount + writes.ModifiedCount + writes.DeletedCount);
        Assert.Equal(original.Revision, saved.Revision);
        Assert.Equal(original.Name, saved.Name);
        Assert.Equal(original.Description, saved.Description);
        Assert.Equal(originalNode.Revision, savedNode.Revision);
        Assert.Equal(originalNode.Name, savedNode.Name);
    }

    [Theory]
    [InlineData("current")]
    [InlineData("absent")]
    [InlineData("null")]
    [InlineData("empty")]
    public async Task Flow_edit_accepts_the_detail_revision_and_invalidates_it_after_commit(string storedVersion)
    {
        var setup = await CreateFlow();
        using var creator = UserClient(setup.Creator);
        using var scope = RootService.CreateScope();
        var flows = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<ApprovalFlow>();
        var update = Builders<ApprovalFlow>.Update;
        if (storedVersion != "current")
        {
            var changed = await flows.UpdateOneAsync(x => x.Id == setup.FlowId, storedVersion switch
            {
                "absent" => update.Unset(x => x.Revision),
                "null" => update.Set(x => x.Revision, null!),
                "empty" => update.Set(x => x.Revision, ""),
                _ => throw new ArgumentOutOfRangeException(nameof(storedVersion))
            });
            Assert.Equal(1, changed.ModifiedCount);
        }
        var detail = await Execute(creator, $"query {{ approvalFlowById(id: \"{setup.FlowId}\") {{ revision }} }}");
        Assert.Null(detail["errors"]);
        var revision = detail["data"]!["approvalFlowById"]!["revision"]!.GetValue<string>();
        Assert.Equal(storedVersion != "current", revision.Length == 0);
        var edit = EditFlowVariables(setup, revision);
        var saved = await Execute(creator, EditFlow, edit);
        Assert.Null(saved["errors"]);
        Assert.Equal(setup.FlowId, saved["data"]!["editApprovalFlow"]!["id"]!.GetValue<string>());
        var persisted = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal("Renamed", persisted.Name);
        Assert.NotEqual(revision, persisted.Revision);
        var replay = await Execute(creator, EditFlow, edit, HttpStatusCode.Conflict);
        Assert.Equal("Conflict", replay["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("cancelApprovalFlow", "id")]
    [InlineData("markNodeAsViewed", "nodeId")]
    public async Task Removed_mutations_are_rejected_by_the_public_schema(string operation, string key)
    {
        var response = await Execute(SuperAdminClient,
            $"mutation {{ {operation}({key}: \"000000000000000000000099\") }}");
        Assert.NotNull(response["errors"]);
        Assert.Contains(operation, response["errors"]!.ToJsonString());
        Assert.Null(response["data"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creator_and_unrelated_user_cannot_close_another_approvers_node(bool creator)
    {
        var setup = await CreateFlow();
        var user = creator ? setup.Creator : await CreateUser();
        using var reviewer = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(reviewer, setup.FlowId);
        var response = await Execute(UserClient(user),
            $"mutation {{ closeApprovalFlow(nodeId: \"{setup.NodeId}\", revision: \"{revision}\") }}");
        Assert.NotNull(response["errors"]);
        Assert.Contains(response["errors"]!.AsArray(), error =>
            error!["message"]?.GetValue<string>() == "仅当前激活节点的审批人可关闭流程." &&
            error["extensions"]?["code"]?.GetValue<string>() == Geex.Validation.ValidateRule.ValidationErrorCode);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        Assert.Equal(ApprovalFlowStatus.Processing, flow.Status);
        Assert.Null(flow.ArchivedAt);
        Assert.Empty(flow.Nodes.SelectMany(x => x.ChatLogs).Where(x => x.LogType == ApprovalFlowNodeLogType.FlowClosed));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Current_approver_closes_and_archives_once(bool creatorIsApprover, bool consulting)
    {
        var setup = await CreateFlow(creatorIsApprover, consulting);
        var client = UserClient(setup.Approver);
        var operation = $"mutation {{ closeApprovalFlow(nodeId: \"{setup.NodeId}\", revision: \"{await ReadFlowRevision(client, setup.FlowId)}\") }}";
        var response = await Execute(client, operation);
        Assert.Null(response["errors"]);
        Assert.True(response["data"]!["closeApprovalFlow"]!.GetValue<bool>());
        DateTimeOffset? archived;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var filters = work.DbContext.DisableAllDataFilters();
            var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
            Assert.Equal(ApprovalFlowStatus.Closed, flow.Status);
            Assert.NotNull(flow.ArchivedAt);
            archived = flow.ArchivedAt;
            Assert.False(flow.CanEditForm);
            Assert.False(flow.ActiveNode!.CanOperate);
            var log = Assert.Single(flow.Nodes.SelectMany(x => x.ChatLogs).Where(x => x.LogType == ApprovalFlowNodeLogType.FlowClosed));
            Assert.Equal(setup.ApproverId, log.FromUserId);
            Assert.Equal("关闭审批流程并归档", log.Message);
        }
        var repeated = await Execute(client, operation);
        Assert.NotNull(repeated["errors"]);
        using var verify = RootService.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = persisted.DbContext.DisableAllDataFilters();
        var reloaded = persisted.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        Assert.Equal(archived, reloaded.ArchivedAt);
        Assert.Single(reloaded.Nodes.SelectMany(x => x.ChatLogs).Where(x => x.LogType == ApprovalFlowNodeLogType.FlowClosed));
    }

    [Fact]
    public async Task Closing_unsubmits_the_entity_and_replacement_preserves_the_closed_result()
    {
        var setup = await CreateFlow(associated: true);
        using var client = UserClient(setup.Approver);
        var closed = await Execute(client,
            $"mutation {{ closeApprovalFlow(nodeId: \"{setup.NodeId}\", revision: \"{await ReadFlowRevision(client, setup.FlowId)}\") }}");
        Assert.Null(closed["errors"]);
        DateTimeOffset? archived;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var filters = work.DbContext.DisableAllDataFilters();
            var entity = work.Query<LifecycleApprovalEntity>().Single(x => x.Id == setup.EntityId);
            Assert.Equal(ApproveStatus.Default, entity.ApproveStatus);
            archived = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId).ArchivedAt;
            Assert.Null(new ApprovalFlowQuery(work).ApprovalFlowByEntity(LifecycleAssociatedEntityType.Lifecycle, setup.EntityId!));
        }
        var replacement = await Execute(UserClient(setup.Creator),
            "mutation($request: CreateApprovalFlowRequest!) { createApprovalFlow(request: $request) { id status } }",
            new { request = new {
                name = "Replacement", associatedEntityId = setup.EntityId, associatedEntityType = "Lifecycle",
                nodes = new[] { new { name = "Review", auditUserId = setup.ApproverId } },
            } });
        Assert.Null(replacement["errors"]);
        var replacementId = replacement["data"]!["createApprovalFlow"]!["id"]!.GetValue<string>();
        using var verify = RootService.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = persisted.DbContext.DisableAllDataFilters();
        var previous = persisted.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        Assert.Equal(ApprovalFlowStatus.Closed, previous.Status);
        Assert.Equal(ApproveStatus.Default, previous.AssociatedEntitySummary!.ApproveStatus);
        Assert.Equal(ApproveStatus.Submitted, persisted.Query<ApprovalFlow>()
            .Single(x => x.Id == replacementId).AssociatedEntitySummary!.ApproveStatus);
        Assert.Equal(archived, previous.ArchivedAt);
        Assert.Equal(replacementId, previous.ReplacedByFlowId);
        Assert.Equal(replacementId, new ApprovalFlowQuery(persisted)
            .ApprovalFlowByEntity(LifecycleAssociatedEntityType.Lifecycle, setup.EntityId!)!.Id);
        Assert.Throws<UserFriendlyException>(() => previous.Archive(ObjectId.GenerateNewId().ToString()));
        Assert.Equal(replacementId, previous.ReplacedByFlowId);
    }

    [Fact]
    public async Task Archive_filter_is_independent_of_the_flow_result()
    {
        var setup = await CreateFlow();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        flow.Status = ApprovalFlowStatus.Finished;
        flow.ArchivedAt = DateTimeOffset.UtcNow;
        await work.SaveChanges();
        using var verify = RootService.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = persisted.DbContext.DisableAllDataFilters();
        var query = new ApprovalFlowQuery(persisted);
        var reloaded = persisted.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        Assert.Equal(ApprovalFlowStatus.Finished, reloaded.Status);
        Assert.NotNull(reloaded.ArchivedAt);
        var archived = await query.ApprovalFlow(new QueryApprovalFlowRequest { Status = ApprovalFlowStatus.Finished, Archived = true });
        var current = await query.ApprovalFlow(new QueryApprovalFlowRequest { Status = ApprovalFlowStatus.Finished, Archived = false });
        Assert.Contains(archived.ToList(), x => x.Id == setup.FlowId);
        Assert.DoesNotContain(current.ToList(), x => x.Id == setup.FlowId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saving_a_stale_approval_revision_returns_a_typed_concurrency_conflict(bool transactionHasSnapshot)
    {
        var setup = await CreateFlow();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var stale = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        var originalDescription = stale.Description;
        var filter = Builders<ApprovalFlow>.Filter.Eq(x => x.Id, stale.Id);
        var collection = work.DbContext.Collection<ApprovalFlow>();
        if (transactionHasSnapshot)
        {
            work.DbContext.Session.StartTransaction();
            var snapshot = await collection.Find(work.DbContext.Session, filter).SingleAsync();
            Assert.Equal(stale.Revision, snapshot.Revision);
        }

        var winningRevision = Guid.NewGuid().ToString("N");
        var winningWrite = await collection.UpdateOneAsync(filter, Builders<ApprovalFlow>.Update.Set(x => x.Revision, winningRevision));
        Assert.Equal(1, winningWrite.ModifiedCount);
        stale.Description = "Must not save the stale edit";
        var conflict = await Assert.ThrowsAsync<RevisionConflictException>(() => work.SaveChanges());
        Assert.Equal(typeof(ApprovalFlow), conflict.EntityType);
        Assert.Equal(stale.Id, conflict.EntityId);
        Assert.Equal(stale.Revision, conflict.ExpectedRevision);
        if (transactionHasSnapshot)
        {
            var code = conflict.InnerException switch
            {
                MongoCommandException command => command.Code,
                MongoWriteException write => write.WriteError.Code,
                _ => -1
            };
            Assert.Equal(112, code);
        }
        else Assert.Null(conflict.InnerException);
        Assert.False(work.DbContext.Session.IsInTransaction);
        var persisted = await collection.Find(filter).SingleAsync();
        Assert.Equal(winningRevision, persisted.Revision);
        Assert.Equal(originalDescription, persisted.Description);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stale_mutation_returns_a_refreshable_conflict_without_uncommitted_data(bool transactionHasSnapshot)
    {
        var setup = await CreateFlow();
        using var actor = UserClient(setup.Approver);
        var winningRevision = Guid.NewGuid().ToString("N");
        using var competingWrite = WithCompetingWrite(async work =>
        {
            if (work.MemoryDataCache.Get<ApprovalFlowNode>(setup.NodeId) == null) return;
            var nodes = work.Collection<ApprovalFlowNode>();
            if (transactionHasSnapshot)
            {
                if (!work.Session.IsInTransaction) work.Session.StartTransaction();
                await nodes.Find(work.Session, x => x.Id == setup.NodeId).SingleAsync();
            }
            await nodes.UpdateOneAsync(x => x.Id == setup.NodeId, Builders<ApprovalFlowNode>.Update.Set(x => x.Revision, winningRevision));
        });
        var body = await Execute(actor, $"mutation {{ markApprovalFlowNodeViewed(nodeId: \"{setup.NodeId}\") }}", expectedStatus: HttpStatusCode.Conflict);
        Assert.Null(body["data"]);
        var error = Assert.Single(body["errors"]!.AsArray());
        Assert.Equal("Conflict", error!["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal("记录已被其他操作更新, 请刷新后重试.", error["message"]!.GetValue<string>());
        Assert.Null(error["extensions"]!["stackTrace"]);
        Assert.Null(error["extensions"]!["message"]);
        using var verify = RootService.CreateScope();
        var work = verify.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var node = await work.DbContext.Collection<ApprovalFlowNode>().Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Equal(winningRevision, node.Revision);
        Assert.False(node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        Assert.False(await work.DbContext.Collection<ApprovalFlowNodeLog>()
            .Find(x => x.ApprovalFlowNodeId == setup.NodeId && x.LogType == ApprovalFlowNodeLogType.View).AnyAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Editing_a_node_advances_the_parent_version_only_when_the_configuration_changes(bool legacyNullRecipients)
    {
        var setup = await CreateFlow();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        if (legacyNullRecipients)
        {
            var changed = await work.DbContext.Collection<ApprovalFlowNode>().UpdateOneAsync(x => x.Id == setup.NodeId,
                Builders<ApprovalFlowNode>.Update.Set(x => x.CarbonCopyUserIds, null!));
            Assert.Equal(1, changed.ModifiedCount);
        }
        var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
        Assert.Empty(node.CarbonCopyUserIds);
        var flow = node.ApprovalFlow.Value;
        var nodeRevision = node.Revision;
        var flowRevision = flow.Revision;
        var edit = new ApprovalFlowNodeData
        {
            AuditRole = node.AuditRole,
            AuditUserId = node.AuditUserId,
            Name = node.Name,
            Description = node.Description,
            CarbonCopyUserIds = [.. node.CarbonCopyUserIds],
        };

        node.Edit(edit);
        await work.SaveChanges();
        Assert.Equal(nodeRevision, node.Revision);
        Assert.Equal(flowRevision, flow.Revision);

        node.Edit(edit with { Name = "Updated review" });
        Assert.Equal(nodeRevision, node.Revision);
        Assert.Equal(flowRevision, flow.Revision);
        await work.SaveChanges();
        Assert.NotEqual(nodeRevision, node.Revision);
        Assert.NotEqual(flowRevision, flow.Revision);

        var savedNode = await work.DbContext.Collection<ApprovalFlowNode>().Find(x => x.Id == node.Id).SingleAsync();
        var savedFlow = await work.DbContext.Collection<ApprovalFlow>().Find(x => x.Id == flow.Id).SingleAsync();
        Assert.Equal("Updated review", savedNode.Name);
        Assert.Equal(node.Revision, savedNode.Revision);
        Assert.Equal(flow.Revision, savedFlow.Revision);
        await work.SaveChanges();
        Assert.Equal(savedNode.Revision, node.Revision);
        Assert.Equal(savedFlow.Revision, flow.Revision);
    }

    [Fact]
    public async Task Starting_an_already_started_node_raises_an_event_and_advances_both_revisions()
    {
        var setup = await CreateFlow(creatorIsApprover: true);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.CreatorId);
        var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
        var status = node.NodeStatus;
        Assert.True(status.HasFlag(ApprovalFlowNodeStatus.Started));
        var nodeRevision = node.Revision;
        var flowRevision = node.ApprovalFlow.Value.Revision;

        await node.Start();
        var started = Assert.Single(work.DbContext.DomainEvents.OfType<ApprovalFlowNodeStartEvent>());
        Assert.Equal(node.Id, started.ApprovalFlowNodeId);
        await work.SaveChanges();

        var persisted = await work.DbContext.Collection<ApprovalFlowNode>().Find(x => x.Id == node.Id).SingleAsync();
        Assert.Equal(status, persisted.NodeStatus);
        Assert.NotEqual(nodeRevision, persisted.Revision);
        var parent = await work.DbContext.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.NotEqual(flowRevision, parent.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saving_the_same_form_values_again_records_an_edit_and_advances_the_owning_revisions(bool nodeForm)
    {
        var setup = await CreateFlow();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var actorId = nodeForm ? setup.ApproverId : setup.CreatorId;
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(actorId);
        var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
        var flow = node.ApprovalFlow.Value;
        if (nodeForm) node.FormFields = [new ApprovalFormField { Key = "reason", Name = "Reason" }];
        else flow.FormFields = [new ApprovalFlowFormField { Key = "reason", Name = "Reason", AllowEdit = true }];
        void SaveForm()
        {
            List<ApprovalFormValue> values = [new() { Key = "reason", Values = ["Reviewed"] }];
            if (nodeForm) node.SaveForm(flow.Revision, values);
            else flow.SaveForm(flow.Revision, values);
        }

        SaveForm();
        await work.SaveChanges();
        var edits = work.DbContext.Collection<ApprovalFlowNodeLog>();
        var editFilter = Builders<ApprovalFlowNodeLog>.Filter.Where(x => x.ApprovalFlowNodeId == node.Id && x.LogType == ApprovalFlowNodeLogType.Edit);
        var firstLog = await edits.Find(editFilter).SingleAsync();
        var flowRevision = flow.Revision;
        var nodeRevision = node.Revision;
        SaveForm();
        await work.SaveChanges();

        var savedFlow = await work.DbContext.Collection<ApprovalFlow>().Find(x => x.Id == flow.Id).SingleAsync();
        var savedNode = await work.DbContext.Collection<ApprovalFlowNode>().Find(x => x.Id == node.Id).SingleAsync();
        Assert.NotEqual(flowRevision, savedFlow.Revision);
        if (nodeForm) Assert.NotEqual(nodeRevision, savedNode.Revision);
        else Assert.Equal(nodeRevision, savedNode.Revision);
        var value = Assert.Single(nodeForm ? savedNode.FormValues : savedFlow.FormValues);
        Assert.Equal("reason", value.Key);
        Assert.Equal("Reviewed", Assert.Single(value.Values));
        var logs = await edits.Find(editFilter).ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Contains(logs, log => log.Id == firstLog.Id);
        Assert.All(logs, log =>
        {
            Assert.Equal(actorId, log.FromUserId);
            Assert.Equal(nodeForm ? "更新节点表单" : "更新流程表单", log.Message);
        });
    }

    [Fact]
    public async Task Adding_a_stakeholder_advances_the_flow_revision_only_when_the_relationship_is_new()
    {
        var setup = await CreateFlow(creatorIsApprover: true);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        var original = flow.Revision;

        var added = flow.EnsureStakeholder(setup.CreatorId, ApprovalFlowOwnershipType.Subscribe);
        Assert.NotNull(added);
        await work.SaveChanges();
        var afterAdd = flow.Revision;
        Assert.NotEqual(original, afterAdd);
        var existing = flow.EnsureStakeholder(setup.CreatorId, ApprovalFlowOwnershipType.Subscribe);
        Assert.Equal(added.Id, existing?.Id);
        await work.SaveChanges();

        var stored = await work.DbContext.Collection<ApprovalFlow>().Find(x => x.Id == flow.Id).SingleAsync();
        Assert.Equal(afterAdd, stored.Revision);
        var relationship = await work.DbContext.Collection<ApprovalFlowUserRef>().Find(x =>
            x.ApprovalFlowId == flow.Id && x.UserId == setup.CreatorId && x.OwnershipType == ApprovalFlowOwnershipType.Subscribe).SingleAsync();
        Assert.Equal(added.Id, relationship.Id);
    }

    [Fact]
    public async Task Viewing_a_node_invalidates_a_concurrent_edit_to_its_parent_flow()
    {
        var setup = await CreateFlow();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        var original = flow.Revision;
        using var client = UserClient(setup.Approver);
        var result = await Execute(client, $"mutation {{ markApprovalFlowNodeViewed(nodeId: \"{setup.NodeId}\") }}");
        Assert.Null(result["errors"]);
        flow.Description = "stale edit";
        var conflict = await Assert.ThrowsAsync<RevisionConflictException>(() => work.SaveChanges());
        Assert.Equal(original, conflict.ExpectedRevision);
        var saved = await work.DbContext.Collection<ApprovalFlow>().Find(x => x.Id == flow.Id).SingleAsync();
        Assert.NotEqual(original, saved.Revision);
        Assert.NotEqual(flow.Description, saved.Description);
    }

    [Fact]
    public async Task A_node_revision_conflict_rolls_back_the_view_and_preserves_the_winning_revision()
    {
        var setup = await CreateFlow();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.ApproverId);
        var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
        var flowRevision = node.ApprovalFlow.Value.Revision;
        var originalStatus = node.NodeStatus;
        Assert.False(originalStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        node.MarkAsViewed();
        Assert.True(node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));

        var nodes = work.DbContext.Collection<ApprovalFlowNode>();
        var filter = Builders<ApprovalFlowNode>.Filter.Eq(x => x.Id, setup.NodeId);
        work.DbContext.Session.StartTransaction();
        var snapshot = await nodes.Find(work.DbContext.Session, filter).SingleAsync();
        var winningRevision = Guid.NewGuid().ToString("N");
        var winner = await nodes.UpdateOneAsync(filter & Builders<ApprovalFlowNode>.Filter.Eq(x => x.Revision, snapshot.Revision),
            Builders<ApprovalFlowNode>.Update.Set(x => x.Revision, winningRevision));
        Assert.Equal(1, winner.ModifiedCount);

        var conflict = await Assert.ThrowsAsync<RevisionConflictException>(() => work.SaveChanges());
        Assert.Equal(typeof(ApprovalFlowNode), conflict.EntityType);
        Assert.Equal(node.Id, conflict.EntityId);
        Assert.False(work.DbContext.Session.IsInTransaction);
        var savedNode = await nodes.Find(filter).SingleAsync();
        Assert.Equal(winningRevision, savedNode.Revision);
        Assert.Equal(originalStatus, savedNode.NodeStatus);
        var savedFlow = await work.DbContext.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(flowRevision, savedFlow.Revision);
    }

    [Fact]
    public async Task Status_migration_preserves_archive_relationship_and_audit_fields_and_is_idempotent()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var collection = work.DbContext.DefaultDb.GetCollection<BsonDocument>(nameof(ApprovalFlow));
        var documents = new BsonValue[] { -1, 2, "Canceled", "Archived", 0, 1 }.Select(status => new BsonDocument
        {
            ["_id"] = ObjectId.GenerateNewId(), ["Status"] = status,
            ["ArchivedAt"] = new BsonDateTime(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)),
            ["ReplacedByFlowId"] = ObjectId.GenerateNewId().ToString(),
            ["CreatorUserId"] = ObjectId.GenerateNewId().ToString(),
            ["FormValues"] = new BsonArray { new BsonDocument { ["Key"] = "reason", ["Values"] = new BsonArray { "Original reason" } } },
        }).ToArray();
        await collection.InsertManyAsync(documents);
        var migration = new _639288672498274456_approval_flow_closed_status();
        await migration.UpgradeAsync(work);
        await migration.UpgradeAsync(work);
        for (var index = 0; index < documents.Length; index++)
        {
            var actual = await collection.Find(Builders<BsonDocument>.Filter.Eq("_id", documents[index]["_id"])).SingleAsync();
            var expected = documents[index].DeepClone().AsBsonDocument;
            expected["Status"] = index < 4 ? 2 : index - 4;
            Assert.Equal(expected, actual);
        }
    }

    private async Task<string> CreateUser()
    {
        var username = "flow_" + ObjectId.GenerateNewId();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Create(new CreateUserRequest
        {
            Username = username, Password = "Approval-test-123!", Nickname = username,
            IsEnable = true, RoleIds = [], Organizations = [],
        });
        await work.SaveChanges();
        return username;
    }

    private async Task<Setup> CreateFlow(bool creatorIsApprover = false, bool consulting = false, bool associated = false,
        bool withDraft = false, bool withEditableField = false, int nodeCount = 1)
    {
        var creator = await CreateUser();
        var approver = creatorIsApprover ? creator : await CreateUser();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var creatorId = work.Query<IUser>().Single(x => x.Username == creator).Id;
        var approverId = work.Query<IUser>().Single(x => x.Username == approver).Id;
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(creatorId);
        var entity = associated ? work.Attach(new LifecycleApprovalEntity()) : null;
        var flow = await new ApprovalFlowMutation(work).CreateApprovalFlow(new CreateApprovalFlowRequest
        {
            RequestNo = associated ? null : Guid.NewGuid().ToString(),
            Name = "Lifecycle " + ObjectId.GenerateNewId(),
            AssociatedEntityId = entity?.Id,
            AssociatedEntityType = associated ? LifecycleAssociatedEntityType.Lifecycle : null,
            Nodes = Enumerable.Range(0, nodeCount).Select(i => new ApprovalFlowNodeData
            {
                Name = i == 0 ? "Review" : $"Review {i + 1}", AuditUserId = i == 0 ? approverId : creatorId
            }).ToList(),
        });
        if (withEditableField)
        {
            flow.FormFields = [new ApprovalFlowFormField { Key = "amount", Name = "Amount", AllowEdit = true }];
            flow.FormValues = [new ApprovalFormValue { Key = "amount", Values = ["100"] }];
        }
        if (withDraft)
        {
            foreach (var node in flow.Nodes)
                node.FormFields = [new ApprovalFormField { Key = "reason", Name = "Reason", Required = true }];
            flow.ActiveNode!.FormValues = [new ApprovalFormValue { Key = "reason", Values = ["Draft"] }];
        }
        if (consulting) flow.ActiveNode!.NodeStatus |= ApprovalFlowNodeStatus.Consulting;
        await work.SaveChanges();
        return new Setup(flow.Id, flow.ActiveNode!.Id, creator, creatorId, approver, approverId, entity?.Id);
    }

    private sealed record Setup(string FlowId, string NodeId, string Creator, string CreatorId, string Approver, string ApproverId, string? EntityId);

    private static async Task<JsonNode> Execute(HttpClient client, string query, object? variables = null, HttpStatusCode? expectedStatus = null,
        [CallerMemberName] string scenario = "")
    {
        var started = DateTimeOffset.UtcNow;
        using var response = await client.PostAsJsonAsync("/graphql", new { query, variables });
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var evidence = Environment.GetEnvironmentVariable("GEEX_APPROVAL_TEST_EVIDENCE");
        if (!CaptureGraphQlAttribute.Enabled && !string.IsNullOrEmpty(evidence))
        {
            Directory.CreateDirectory(evidence);
            await File.WriteAllTextAsync(Path.Combine(evidence, Guid.NewGuid().ToString("N") + ".json"),
                JsonSerializer.Serialize(new { scenario, query, variables, status = (int)response.StatusCode,
                    startedAt = started, finishedAt = DateTimeOffset.UtcNow, response = body }));
        }
        if (expectedStatus.HasValue) Assert.Equal(expectedStatus.Value, response.StatusCode);
        return body;
    }
}

public class LifecycleApprovalEntity : Entity<LifecycleApprovalEntity>, IApproveEntity
{
    internal Action<ApprovalFlowStatus>? ObserveTransition { get; set; }
    public ApproveStatus ApproveStatus { get; set; }
    public string? ApproveRemark { get; set; }
    public bool Submittable => ApproveStatus == ApproveStatus.Default;
}

public class LifecycleAssociatedEntityType(string value, Type type) : ApprovalFlowAssociatedEntityType(value, type)
{
    public static LifecycleAssociatedEntityType Lifecycle { get; } = new("Lifecycle", typeof(LifecycleApprovalEntity));

    protected override Task OnApprove(IApproveEntity entity) => Observe(entity, ApprovalFlowStatus.Finished);
    protected override Task OnClose(IApproveEntity entity) => Observe(entity, ApprovalFlowStatus.Closed);

    private static Task Observe(IApproveEntity entity, ApprovalFlowStatus status)
    {
        ((LifecycleApprovalEntity)entity).ObserveTransition?.Invoke(status);
        return Task.CompletedTask;
    }
}
