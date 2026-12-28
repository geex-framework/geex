using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Gql;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Volo.Abp;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    private const string SubmitStandalone =
        "mutation($request: CreateApprovalFlowRequest!) { createApprovalFlow(request: $request) { id name } }";

    private static object Standalone(string? requestNo, string reviewer, string name) => new
    {
        request = new { requestNo, name, nodes = new[] { new { name = "Review", auditUserId = reviewer } } }
    };

    private static string CreatedFlowId(JsonNode result)
    {
        Assert.Null(result["errors"]);
        return result["data"]!["createApprovalFlow"]!["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Standalone_creation_separates_business_intent_from_retries_and_checks_the_actor()
    {
        var first = await CreateUser();
        var second = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == first).Id;
        using var client = UserClient(first);
        using var other = UserClient(second);
        var key = Guid.NewGuid().ToString();
        var name = "Travel " + ObjectId.GenerateNewId();
        var input = Standalone(key, reviewer, name);
        foreach (var missing in new[] { null, "", "invalid", Guid.Empty.ToString() })
        {
            var invalid = await Execute(client, SubmitStandalone, Standalone(missing, reviewer, name));
            Assert.Contains("请求号", Assert.Single(invalid["errors"]!.AsArray())!["message"]!.GetValue<string>());
        }

        var original = CreatedFlowId(await Execute(client, SubmitStandalone, input));
        var changed = await Execute(client, SubmitStandalone, Standalone(key, reviewer, name + " changed"));
        Assert.Contains("内容", Assert.Single(changed["errors"]!.AsArray())!["message"]!.GetValue<string>());
        Assert.Null(changed["errors"]![0]!["extensions"]?["unregisteredRequestNo"]);
        Assert.Equal(original, CreatedFlowId(await Execute(client, SubmitStandalone, input)));
        var separate = CreatedFlowId(await Execute(client, SubmitStandalone, Standalone(Guid.NewGuid().ToString(), reviewer, name)));
        var foreign = CreatedFlowId(await Execute(other, SubmitStandalone, input));
        Assert.Equal(3, new[] { original, separate, foreign }.Distinct().Count());

        using var scope = RootService.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flows = saved.Query<ApprovalFlow>().Where(x => x.Name == name).ToList();
        Assert.Equal(3, flows.Count);
        Assert.Equal(2, flows.Count(x => x.CreatorUserId == reviewer));
        Assert.NotEqual(reviewer, flows.Single(x => x.Id == foreign).CreatorUserId);
        Assert.False(saved.Query<ApprovalFlow>().Any(x => x.Name == name + " changed"));
    }

    [Fact]
    public async Task Standalone_retry_uses_original_content_after_template_change_only_within_the_same_tenant()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var id = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(id);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Travel " + ObjectId.GenerateNewId(), Description = "Travel",
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditRole = "Manager", AuditUserId = id }]
        });
        await work.SaveChanges();
        var number = Guid.NewGuid().ToString();
        var revision = template.Revision;
        var node = template.Nodes.Single().Id;
        object Input(string key) => new
        {
            request = new
            {
                name = template.Name, requestNo = key, templateId = template.Id, templateRevision = revision,
                nodes = new[] { new { id = node, auditUserId = id } }
            }
        };
        using var client = UserClient(username);
        var original = CreatedFlowId(await Execute(client, SubmitStandalone, Input(number)));
        var separate = CreatedFlowId(await Execute(client, SubmitStandalone, Input(Guid.NewGuid().ToString())));
        Assert.NotEqual(original, separate);
        template.Edit(new EditApprovalFlowTemplateRequest
        {
            Id = template.Id, Revision = revision, Name = template.Name, Description = "Revised",
            ApprovalFlowNodeTemplates = [new() { Name = "Changed", AuditRole = "Manager", AuditUserId = id }]
        });
        await work.SaveChanges();
        Assert.NotEqual(revision, template.Revision);
        Assert.Equal(original, CreatedFlowId(await Execute(client, SubmitStandalone, Input(number))));
        var staleNumber = Guid.NewGuid().ToString();
        var stale = await Execute(client, SubmitStandalone, Input(staleNumber));
        Assert.Equal("Conflict", Assert.Single(stale["errors"]!.AsArray())!["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal(staleNumber, (string?)stale["errors"]![0]!["extensions"]?["unregisteredRequestNo"]);
        Assert.Equal("RevisionChanged", (string?)stale["errors"]![0]!["extensions"]?["reason"]);

        using var foreign = RootService.CreateScope();
        using var tenant = foreign.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("other_" + ObjectId.GenerateNewId());
        using var user = foreign.ServiceProvider.GetRequiredService<ICurrentUser>().Change(id);
        var scoped = foreign.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var error = await Assert.ThrowsAsync<RequestNotRegisteredException>(() => new ApprovalFlowMutation(scoped)
            .CreateApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = template.Name, RequestNo = number, TemplateId = template.Id, TemplateRevision = revision,
                Nodes = [new() { Id = node, AuditUserId = id }]
            }));
        Assert.Contains("模板不存在或无权访问", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("unknown")]
    public async Task Invalid_form_keys_leave_the_request_number_available(string? key)
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var client = UserClient(username);
        var requestNo = Guid.NewGuid().ToString();
        var name = "Check field " + ObjectId.GenerateNewId();
        var request = new
        {
            requestNo, name, formValues = new[] { new { key, values = new[] { "Answer" } } },
            nodes = new[] { new { name = "Review", auditUserId = reviewer } }
        };
        var rejected = await Execute(client, SubmitStandalone, new { request });
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.Equal("VALIDATION_ERROR", (string?)error["extensions"]?["code"]);
        Assert.Equal(requestNo, (string?)error["extensions"]?["unregisteredRequestNo"]);
        Assert.Contains("字段", (string)error["message"]!);
        Assert.False(work.Query<ApprovalFlow>().Any(x => x.Name == name));
        CreatedFlowId(await Execute(client, SubmitStandalone, Standalone(requestNo, reviewer, name)));
        Assert.Single(work.Query<ApprovalFlow>().Where(x => x.Name == name).ToList());
    }

    [Fact]
    public async Task Standalone_no_form_retries_accept_null_omitted_and_empty_values()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var client = UserClient(username);
        var requestNo = Guid.NewGuid().ToString();
        var name = "No form " + ObjectId.GenerateNewId();
        Task<JsonNode> Submit(ApprovalFormValue[]? values) => Execute(client, SubmitStandalone,
            new { request = new { requestNo, name, formValues = values, nodes = new[] { new { name = "Review", auditUserId = reviewer } } } });

        var original = CreatedFlowId(await Submit(null));
        Assert.Equal(original, CreatedFlowId(await Execute(client, SubmitStandalone, Standalone(requestNo, reviewer, name))));
        Assert.Equal(original, CreatedFlowId(await Submit([])));
        Assert.Single(work.Query<ApprovalFlow>().Where(x => x.Name == name).ToList());
    }

    [Fact]
    public async Task Standalone_concurrent_submissions_commit_one_flow_and_one_activation()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        var name = "Concurrent " + ObjectId.GenerateNewId();
        var input = Standalone(Guid.NewGuid().ToString(), reviewer, name);
        using var first = UserClient(username);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = 0;
        JsonNode[] responses;
        using (WithCompetingWrite(async context =>
        {
            if (!context.MemoryDataCache[typeof(ApprovalFlow)].Values.OfType<ApprovalFlow>().Any(x => x.Name == name)) return;
            if (Interlocked.Increment(ref arrivals) == 2) both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }))
        {
            responses = await Task.WhenAll(Execute(first, SubmitStandalone, input), Execute(first, SubmitStandalone, input));
        }

        Assert.Equal(2, arrivals);
        var id = CreatedFlowId(await Execute(first, SubmitStandalone, input));
        Assert.Contains(responses, response => response["errors"] == null);
        Assert.All(responses.Where(response => response["errors"] != null), response =>
        {
            var extensions = Assert.Single(response["errors"]!.AsArray())!["extensions"]!;
            Assert.Equal("Conflict", extensions["code"]!.GetValue<string>());
            Assert.Null(extensions["unregisteredRequestNo"]);
        });
        Assert.All(responses.Where(response => response["errors"] == null), response => Assert.Equal(id, CreatedFlowId(response)));
        using var scope = RootService.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flow = Assert.Single(saved.Query<ApprovalFlow>().Where(x => x.Name == name).ToList());
        Assert.Equal(id, flow.Id);
        var node = Assert.Single(flow.Nodes.ToList());
        Assert.True(node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Started));
        Assert.Single(saved.Query<ApprovalFlowNodeLog>().Where(x => x.ApprovalFlowNodeId == node.Id &&
            x.LogType == ApprovalFlowNodeLogType.FlowCreated).ToList());
    }

    [Fact]
    public async Task Standalone_same_operation_reuses_the_pending_flow_and_rolls_back_on_different_input()
    {
        var username = await CreateUser();
        using var client = UserClient(username);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        var key = Guid.NewGuid().ToString();
        var name = "Aliased " + ObjectId.GenerateNewId();
        var input = Standalone(key, reviewer, name);
        const string twice = """
            mutation($a: CreateApprovalFlowRequest!, $b: CreateApprovalFlowRequest!) {
              first: createApprovalFlow(request: $a) { id }
              second: createApprovalFlow(request: $b) { id }
            }
            """;
        var a = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(input))!["request"];
        var b = a!.DeepClone();
        b["name"] = "Other";
        var rejected = await Execute(client, twice, new { a, b });
        Assert.NotNull(rejected["errors"]);
        Assert.False(work.Query<ApprovalFlow>().Any(x => x.Name == name));
        var response = await Execute(client, twice, new { a, b = a });
        Assert.Null(response["errors"]);
        var id = response["data"]!["first"]!["id"]!.GetValue<string>();
        Assert.Equal(id, response["data"]!["second"]!["id"]!.GetValue<string>());
        Assert.Equal(id, CreatedFlowId(await Execute(client, SubmitStandalone, input)));
    }

    [Fact]
    public async Task Template_text_defaults_survive_creation_and_editing()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Import " + ObjectId.GenerateNewId(),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditRole = "Reviewer" }]
        });
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        var edited = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = edited.Query<ApprovalFlowTemplate>().Single(x => x.Id == template.Id);
        Assert.Equal("", saved.Description);
        Assert.Equal("Reviewer", Assert.Single(saved.Nodes).AuditRole);
        saved.Edit(new EditApprovalFlowTemplateRequest
        {
            Id = saved.Id, Name = saved.Name, Revision = saved.Revision, Description = "Updated",
            ApprovalFlowNodeTemplates = [new() { Name = "Review" }]
        });
        await edited.SaveChanges();
        using var verify = RootService.CreateScope();
        var stored = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlowTemplate>()
            .Single(x => x.Id == template.Id);
        Assert.Equal("Updated", stored.Description);
        Assert.Equal("", Assert.Single(stored.Nodes).AuditRole);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Template_text_is_consistent_in_mixed_pages_and_details_for_legacy_records(bool absent)
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(user);
        var prefix = ObjectId.GenerateNewId().ToString();
        ApprovalFlowTemplate Create(string suffix) => work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = prefix + suffix, Description = "Travel",
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = user, AuditRole = "Manager" }]
        });
        var legacy = Create("Legacy");
        var complete = Create("Complete");
        await work.SaveChanges();
        var update = Builders<ApprovalFlowTemplate>.Update;
        var result = await work.DbContext.Collection<ApprovalFlowTemplate>().UpdateOneAsync(x => x.Id == legacy.Id,
            absent ? update.Unset(x => x.Description).Unset("Nodes.0.AuditRole")
                : update.Set(x => x.Description, null!).Set("Nodes.0.AuditRole", (string?)null));
        Assert.Equal(1, result.ModifiedCount);
        using var client = UserClient(username);
        var body = await Execute(client, """
            query($name: String!, $id: String!) {
              approvalFlowTemplate(request: {name: $name}, skip: 0, take: 10) {
                items { id description nodes { auditRole } }
              }
              approvalFlowTemplateById(id: $id) { id description nodes { auditRole } }
            }
            """, new { name = prefix, id = legacy.Id });
        Assert.Null(body["errors"]);
        var rows = body["data"]!["approvalFlowTemplate"]!["items"]!.AsArray();
        Assert.Equal(2, rows.Count);
        var regular = rows.Single(x => x!["id"]!.GetValue<string>() == complete.Id)!;
        Assert.Equal("Travel", regular["description"]!.GetValue<string>());
        Assert.Equal("Manager", regular["nodes"]![0]!["auditRole"]!.GetValue<string>());
        var item = rows.Single(x => x!["id"]!.GetValue<string>() == legacy.Id)!;
        Assert.Equal("", item["description"]!.GetValue<string>());
        Assert.Equal("", item["nodes"]![0]!["auditRole"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(item, body["data"]!["approvalFlowTemplateById"]));
    }

    [Fact]
    public async Task Creation_from_the_same_template_preserves_snapshots_roles_and_close_recipients()
    {
        var creator = await CreateUser();
        var approver = await CreateUser();
        var copy = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var creatorId = work.Query<IUser>().Single(x => x.Username == creator).Id;
        var approverId = work.Query<IUser>().Single(x => x.Username == approver).Id;
        var copyId = work.Query<IUser>().Single(x => x.Username == copy).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(creatorId);
        var name = "Template " + ObjectId.GenerateNewId();
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = name, Description = "Travel", Tags = ["Finance"],
            ApprovalFlowNodeTemplates =
            [
                new()
                {
                    Name = "Review", AuditRole = "Reviewer", AuditUserId = approverId, CarbonCopyUserIds = [copyId],
                    FormFields = [new() { Key = "note", Name = "Note", Required = true }]
                },
                new() { Name = "Confirm", AuditUserId = approverId, CarbonCopyUserIds = [copyId, creatorId] }
            ]
        });
        await work.SaveChanges();

        var direct = work.Create(template);
        var requested = work.Create(new CreateApprovalFlowRequest
        {
            TemplateId = template.Id, TemplateRevision = template.Revision, Name = name, Description = "Travel", Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id }).ToList()
        });
        var flows = new[] { direct, requested };
        foreach (var flow in flows) await flow.Start();
        await work.SaveChanges();

        using var client = UserClient(approver);
        foreach (var flow in flows)
        {
            var response = await Execute(client,
                $"mutation {{ closeApprovalFlow(nodeId: \"{flow.ActiveNode!.Id}\", revision: \"{flow.Revision}\") }}");
            Assert.Null(response["errors"]);
            Assert.True(response["data"]!["closeApprovalFlow"]!.GetValue<bool>());
        }

        using var read = RootService.CreateScope();
        var persisted = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var closed = persisted.Query<Message>().Where(x => x.Title.Contains("已关闭并归档")).ToList();
        foreach (var id in flows.Select(x => x.Id))
        {
            var flow = persisted.Query<ApprovalFlow>().Single(x => x.Id == id);
            Assert.Equal(ApprovalFlowStatus.Closed, flow.Status);
            Assert.Equal(template.Id, flow.TemplateId);
            Assert.Equal(name, flow.TemplateName);
            Assert.Equal("Travel", flow.Description);
            Assert.Equal("Finance", Assert.Single(flow.Tags));
            var nodes = flow.Nodes.ToList();
            Assert.Equal(["Review", "Confirm"], nodes.Select(n => n.Name));
            Assert.Equal([0, 1], nodes.Select(n => n.Index));
            Assert.All(nodes, n =>
            {
                Assert.True(n.IsFromTemplate);
                Assert.Equal(approverId, n.AuditUserId);
            });
            Assert.Equal("Reviewer", nodes[0].AuditRole);
            Assert.Equal("note", Assert.Single(nodes[0].FormFields).Key);
            Assert.Equal([copyId, creatorId], nodes[1].CarbonCopyUserIds);
            var message = Assert.Single(closed, m => m.Meta?["ApprovalFlowId"]?.GetValue<string>() == id);
            Assert.Equal(new[] { creatorId, approverId, copyId }.Order(), message.ToUserIds.Order());
            var roles = flow.Stakeholders.ToList();
            Assert.Equal(4, roles.Count);
            Assert.Contains(roles, x => x.UserId == creatorId && x.OwnershipType == ApprovalFlowOwnershipType.Create);
            Assert.Contains(roles, x => x.UserId == approverId && x.OwnershipType == ApprovalFlowOwnershipType.Participate);
            Assert.Contains(roles, x => x.UserId == copyId && x.OwnershipType == ApprovalFlowOwnershipType.CarbonCopy);
            Assert.Contains(roles, x => x.UserId == creatorId && x.OwnershipType == ApprovalFlowOwnershipType.CarbonCopy);
        }
    }

    [Theory]
    [InlineData(true, 0, null)]
    [InlineData(true, 1, "")]
    [InlineData(true, 1, "  ")]
    [InlineData(false, 1, null)]
    [InlineData(false, 1, "  ")]
    public async Task Creation_rejects_missing_final_approvers_without_leaving_partial_entities(
        bool direct, int index, string? missing)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var name = "Incomplete " + ObjectId.GenerateNewId();
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = name,
            ApprovalFlowNodeTemplates =
            [
                new() { Name = name, AuditUserId = index == 0 ? missing : GeexConstants.SuperAdminId },
                new() { Name = name, AuditUserId = index == 1 ? missing : GeexConstants.SuperAdminId }
            ]
        });
        await work.SaveChanges();
        var error = Assert.Throws<UserFriendlyException>(() => direct
            ? work.Create(template)
            : work.Create(new CreateApprovalFlowRequest { Name = name, TemplateId = template.Id, TemplateRevision = template.Revision, Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id }).ToList() }));
        // 调用方捕获业务异常后仍可提交工作单元中的其他变更.
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Assert.True(check.Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id));
        Assert.False(check.Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
        Assert.False(check.Query<ApprovalFlowNode>().Any(x => x.Name == name));
        Assert.Contains("审批人", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    public async Task Custom_node_names_are_checked_before_attaching_any_part_of_the_flow(string? missing)
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(user);
        var name = "Travel " + ObjectId.GenerateNewId();
        var invalid = new ApprovalFlowNodeData { AuditUserId = user, Name = missing, Index = 91, IsFromTemplate = true };
        var input = new CreateApprovalFlowRequest
        {
            Name = name, Nodes = [new() { Name = "Review", AuditUserId = user }, invalid]
        };
        var error = Assert.Throws<UserFriendlyException>(() => work.Create(input));
        Assert.Equal("请填写第 2 个审批节点的名称.", error.Message);
        Assert.Contains("名称", Assert.Throws<UserFriendlyException>(() => work.Create(invalid)).Message);
        var definition = new ApprovalFlowNodeTemplate(new ApprovalFlowNodeTemplateData { Name = missing!, AuditUserId = user }, 1);
        Assert.Equal(error.Message, Assert.Throws<UserFriendlyException>(() => work.Create(definition)).Message);
        await work.SaveChanges();

        using var scope = RootService.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = saved.DbContext.DisableAllDataFilters();
        Assert.False(saved.Query<ApprovalFlow>().Any(x => x.Name == name));
        Assert.False(saved.Query<ApprovalFlowNode>().Any(x => x.AuditUserId == user));
    }

    [Fact]
    public async Task Missing_custom_name_leaves_no_todo_and_does_not_consume_the_request_number()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var client = UserClient(username);
        var name = "Travel " + ObjectId.GenerateNewId();
        var number = Guid.NewGuid().ToString();
        var rejected = await Execute(client, SubmitStandalone, new
        {
            request = new { name, requestNo = number, nodes = new[] { new { auditUserId = reviewer } } }
        });
        Assert.NotNull(rejected["errors"]);
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.Equal(Geex.Validation.ValidateRule.ValidationErrorCode, error["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal("请填写第 1 个审批节点的名称.", error["message"]!.GetValue<string>());
        using (var scope = RootService.CreateScope())
        {
            var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = saved.DbContext.DisableAllDataFilters();
            Assert.False(saved.Query<ApprovalFlow>().Any(x => x.Name == name));
            Assert.False(saved.Query<ApprovalFlowNode>().Any(x => x.AuditUserId == reviewer));
            Assert.False(saved.Query<Message>().Any(x => x.Title.Contains(name)));
        }

        var corrected = Standalone(number, reviewer, name);
        var id = CreatedFlowId(await Execute(client, SubmitStandalone, corrected));
        Assert.Equal(id, CreatedFlowId(await Execute(client, SubmitStandalone, corrected)));
        Assert.Equal("Review", work.Query<ApprovalFlow>().Single(x => x.Name == name).ActiveNode!.Name);
    }

    [Fact]
    public async Task Legacy_unnamed_nodes_remain_readable_and_can_be_approved_in_order()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var client = UserClient(username);
        var name = "Travel " + ObjectId.GenerateNewId();
        var id = CreatedFlowId(await Execute(client, SubmitStandalone, new
        {
            request = new
            {
                name, requestNo = Guid.NewGuid().ToString(),
                nodes = new[] { new { name = "Review", auditUserId = reviewer }, new { name = "Confirm", auditUserId = reviewer } }
            }
        }));
        var nodes = work.Query<ApprovalFlowNode>().Where(x => x.ApprovalFlowId == id).OrderBy(x => x.Index).ToList();
        var collection = work.DbContext.Collection<ApprovalFlowNode>();
        var update = Builders<ApprovalFlowNode>.Update;
        Assert.Equal(1, (await collection.UpdateOneAsync(x => x.Id == nodes[0].Id, update.Unset(x => x.Name))).ModifiedCount);
        Assert.Equal(1, (await collection.UpdateOneAsync(x => x.Id == nodes[1].Id, update.Set(x => x.Name, null!))).ModifiedCount);

        foreach (var node in nodes)
        {
            var detail = await Execute(client, """
                query($id: String!) {
                  approvalFlowById(id: $id) { revision activeNode { id name auditUserId } nodes { id name } }
                }
                """, new { id });
            Assert.Null(detail["errors"]);
            var flow = detail["data"]!["approvalFlowById"]!;
            var active = flow["activeNode"]!;
            Assert.Equal(node.Id, active["id"]!.GetValue<string>());
            Assert.Equal(reviewer, active["auditUserId"]!.GetValue<string>());
            Assert.Equal($"审批节点 {node.Index + 1}", active["name"]!.GetValue<string>());
            Assert.Equal(["审批节点 1", "审批节点 2"], flow["nodes"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()));
            var approved = await Execute(client, ApproveNode,
                new { request = new { nodeId = node.Id, revision = flow["revision"]!.GetValue<string>(), message = "OK" } });
            Assert.Null(approved["errors"]);
        }

        using var scope = RootService.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Single(x => x.Id == id);
        Assert.Equal(ApprovalFlowStatus.Finished, saved.Status);
        Assert.Equal(nodes.Select(x => x.Id), saved.Nodes.Select(x => x.Id).ToList());
    }

    [Fact]
    public void Creation_rejects_blank_approvers_for_custom_flows_and_standalone_nodes()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var node = new ApprovalFlowNodeData { Name = "Review", AuditUserId = "  " };
        var template = new ApprovalFlowNodeTemplate(new ApprovalFlowNodeTemplateData { Name = "Review" }, 0);
        var request = new CreateApprovalFlowRequest { Name = "Custom", Nodes = [node] };
        Assert.Contains("审批人", Assert.Throws<UserFriendlyException>(() => work.Create(request)).Message);
        Assert.Contains("审批人", Assert.Throws<UserFriendlyException>(() => work.Create(node)).Message);
        Assert.Contains("审批人", Assert.Throws<UserFriendlyException>(() => work.Create(template)).Message);
    }

    [Fact]
    public async Task Creation_submits_the_associated_entity_only_after_retry_with_all_approvers()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var userId = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(userId);
        var entity = work.Attach(new LifecycleApprovalEntity());
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Retry " + ObjectId.GenerateNewId(),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = userId }, new() { Name = "Confirm" }]
        });
        await work.SaveChanges();
        using var client = UserClient(username);
        Task<JsonNode> Submit(string? approver) => Execute(client,
            "mutation($request: CreateApprovalFlowRequest!) { createApprovalFlow(request: $request) { id } }",
            new { request = new
            {
                name = template.Name, templateId = template.Id, templateRevision = template.Revision, associatedEntityType = "Lifecycle", associatedEntityId = entity.Id,
                nodes = new[] { new { id = template.Nodes[0].Id, auditUserId = (string?)" " }, new { id = template.Nodes[1].Id, auditUserId = approver } }
            } });

        var rejected = await Submit(null);
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.Equal(Geex.Validation.ValidateRule.ValidationErrorCode, error["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal("请确定各节点审批人.", error["message"]!.GetValue<string>());
        using (var before = RootService.CreateScope())
        {
            var saved = before.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.False(saved.Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
            Assert.Equal(ApproveStatus.Default, saved.Query<LifecycleApprovalEntity>().Single(x => x.Id == entity.Id).ApproveStatus);
        }

        var accepted = await Submit(GeexConstants.SuperAdminId);
        Assert.Null(accepted["errors"]);
        var id = accepted["data"]!["createApprovalFlow"]!["id"]!.GetValue<string>();
        using var after = RootService.CreateScope();
        var persisted = after.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flow = persisted.Query<ApprovalFlow>().Single(x => x.TemplateId == template.Id);
        Assert.Equal(id, flow.Id);
        Assert.True(flow.ActiveNode!.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Started));
        Assert.Equal([userId, GeexConstants.SuperAdminId], flow.Nodes.ToList().Select(x => x.AuditUserId));
        Assert.Equal(ApproveStatus.Submitted, persisted.Query<LifecycleApprovalEntity>().Single(x => x.Id == entity.Id).ApproveStatus);
    }

    [Fact]
    public async Task Creation_uses_supplied_approvers_and_form_values_without_mutating_inputs()
    {
        var original = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var originalId = work.Query<IUser>().Single(x => x.Username == original).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Form " + ObjectId.GenerateNewId(),
            FormFields = [new() { Key = "reason", Name = "Reason", Required = true }],
            ApprovalFlowNodeTemplates =
            [
                new() { Name = "Assign" },
                new() { Name = "Override", AuditUserId = originalId }
            ]
        });
        await work.SaveChanges();
        Assert.Contains("流程表单", Assert.Throws<UserFriendlyException>(() => work.Create(template)).Message);
        var request = new CreateApprovalFlowRequest
        {
            Name = "Custom", TemplateId = template.Id, TemplateRevision = template.Revision, FormValues = [new() { Key = "reason", Values = ["Travel"] }],
            Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id, AuditUserId = GeexConstants.SuperAdminId }).ToList()
        };
        var flow = work.Create(request);
        Assert.All(request.Nodes, n =>
        {
            Assert.Null(n.ApprovalFlowId);
            Assert.Null(n.Name);
        });
        Assert.Null(template.Nodes[0].AuditUserId);
        Assert.Equal(originalId, template.Nodes[1].AuditUserId);
        request.FormValues[0].Values.Clear();
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Single(x => x.Id == flow.Id);
        Assert.Equal("Custom", saved.Name);
        Assert.Equal("Travel", Assert.Single(Assert.Single(saved.FormValues).Values));
        Assert.Equal(["Assign", "Override"], saved.Nodes.Select(n => n.Name).ToList());
        Assert.All(saved.Nodes, n => Assert.Equal(GeexConstants.SuperAdminId, n.AuditUserId));
        var participants = saved.Stakeholders.Where(x => x.OwnershipType == ApprovalFlowOwnershipType.Participate).ToList();
        Assert.Equal(GeexConstants.SuperAdminId, Assert.Single(participants).UserId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creation_rechecks_template_visibility_and_disabled_approvers(bool direct)
    {
        var approver = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Query<User>().Single(x => x.Username == approver);
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Restricted " + ObjectId.GenerateNewId(),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = user.Id }]
        });
        await work.SaveChanges();
        ApprovalFlow Create(IUnitOfWork current) => direct ? current.Create(template)
            : current.Create(new CreateApprovalFlowRequest { Name = template.Name, TemplateId = template.Id, TemplateRevision = template.Revision, Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id }).ToList() });
        using (var other = RootService.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("other_" + ObjectId.GenerateNewId()))
        using (other.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId))
        {
            var foreign = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.Contains("模板不存在或无权访问", Assert.Throws<UserFriendlyException>(() => Create(foreign)).Message);
        }
        user.IsEnable = false;
        await work.SaveChanges();
        Assert.Contains("启用账号", Assert.Throws<UserFriendlyException>(() => Create(work)).Message);
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        Assert.False(read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
    }
}
