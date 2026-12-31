using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Settings;
using Geex.Extensions.Identity;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Geex.Gql;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Gql.Types;
using Geex.MultiTenant;
using HotChocolate.Types;

namespace Geex.Extensions.ApprovalFlows.Gql;

public class ApprovalFlowMutation : MutationExtension<ApprovalFlowMutation>
{
    public Task<bool> DeleteApprovalFlowTemplate(RevisionTarget[] targets) => _uow.DeleteReviewedAsync<ApprovalFlowTemplate>(targets);

    protected override void Configure(IObjectTypeDescriptor<ApprovalFlowMutation> descriptor)
    {
        descriptor.Field(x => x.DeleteApprovalFlowTemplate(default!)).Authorize();
        descriptor.Field(x => x.SaveApprovalFlowTags(default!, default!)).Authorize(SettingsPermission.Edit);
        descriptor.Field(x => x.SaveFlowConfig(default!, default!)).Authorize(ApprovalFlowPermission.SaveFlowConfig);
        base.Configure(descriptor);
    }

    private IUnitOfWork _uow;

    public ApprovalFlowMutation(IUnitOfWork uow) => _uow = uow;

    public async Task<ApprovalFlow> CreateApprovalFlow(CreateApprovalFlowRequest request)
    {
        if (request.AssociatedEntityType == null)
            return await ApprovalFlow.StartStandaloneAsync(_uow, request);

        if (request.AssociatedEntityType?.StartPermission is { } permission)
            await _uow.RequirePermission(permission);
        var entity = _uow.Create(request);
        await entity.Start();
        return entity;
    }

    public async Task<ApprovalFlow> EditApprovalFlow(EditApprovalFlowRequest request)
    {
        var entity = RequireFlow(request.Id);
        EnsureCreator(entity);
        entity.Edit(request);
        return entity;
    }

    public async Task<bool> CloseApprovalFlow(string nodeId, string revision)
    {
        var node = RequireNode(nodeId);
        await node.ApprovalFlow.Value.CloseAsync(nodeId, revision);
        return true;
    }

    public async Task<bool> FinishApprovalFlow(string id, string revision)
    {
        var entity = RequireFlow(id);
        EnsureCreator(entity);
        entity.RequireRevision(revision);
        await entity.Finish();
        return true;
    }

    public async Task<ApprovalFlowNode> ApproveApprovalFlowNode(ApproveApprovalFlowNodeRequest request)
    {
        var node = RequireNode(request.NodeId);
        await node.Approve(request);
        return node;
    }

    public async Task<ApprovalFlowNode> WithdrawApprovalFlowNode(string nodeId, string revision)
    {
        var node = RequireNode(nodeId);
        await node.Withdraw(revision);
        return node;
    }

    public async Task<ApprovalFlowNode> RejectApprovalFlowNode(string nodeId, string message, string targetNodeId, string revision)
    {
        var node = RequireNode(nodeId);
        await node.BulkReject(message, targetNodeId, revision);
        return node;
    }

    public async Task<ApprovalFlowNode> ConsultApprovalFlowNode(string nodeId, string userId, string message, string revision)
    {
        var node = RequireNode(nodeId);
        await node.Consult(userId, message, revision);
        return node;
    }

    public async Task<ApprovalFlowNode> TransferApprovalFlowNode(string nodeId, string userId, string revision)
    {
        var node = RequireNode(nodeId);
        await node.Transfer(userId, revision);
        return node;
    }

    public async Task<ApprovalFlowNode> CarbonCopyApprovalFlowNode(string nodeId, List<string> userIds, string revision)
    {
        var node = RequireNode(nodeId);
        await node.CarbonCopy(userIds, revision);
        return node;
    }

    public ApprovalFlowNode ReplyApprovalFlowNode(string nodeId, string consultationId, string message)
    {
        var node = RequireNode(nodeId);
        node.Reply(consultationId, message);
        return node;
    }

    public async Task<bool> MarkApprovalFlowNodeViewed(string nodeId)
    {
        var node = RequireNode(nodeId);
        node.MarkAsViewed();
        return true;
    }

    public async Task<ApprovalFlowTemplate> CreateApprovalFlowTemplate(CreateApprovalFlowTemplateRequest request)
    {
        var entity = _uow.Create(request);
        return entity;
    }

    public async Task<ApprovalFlowTemplate> EditApprovalFlowTemplate(EditApprovalFlowTemplateRequest request)
    {
        var entity = ApprovalFlowTemplate.RequireVisible(_uow, request.Id);
        entity.Edit(request);
        return entity;
    }

    public ApprovalFlow SaveApprovalFlowForm(string id, string revision, List<ApprovalFormValue> values)
    {
        var flow = RequireFlow(id);
        flow.SaveForm(revision, values);
        return flow;
    }

    public ApprovalFlowNode SaveApprovalFlowNodeForm(string nodeId, string revision, List<ApprovalFormValue> values)
    {
        var node = RequireNode(nodeId);
        node.SaveForm(revision, values);
        return node;
    }

    public async Task<ApprovalFlowNode> ConsultApprovalFlowNodeUsers(string nodeId, List<string> userIds, string message, string revision)
    {
        var node = RequireNode(nodeId);
        await node.ConsultUsers(userIds, message, revision);
        return node;
    }

    public async Task<List<string>> SaveApprovalFlowTags(List<string> tags, string revision)
    {
        var setting = await SaveSetting(ApprovalFlowSettings.Tags, JsonSerializer.SerializeToNode(tags), revision);
        return setting.Value!.Deserialize<List<string>>()!;
    }

    public async Task<bool> SaveFlowConfig(string value, string revision)
    {
        JsonNode? config;
        try
        {
            config = JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            throw ApprovalFlowSettings.InvalidFlowConfig();
        }

        await SaveSetting(ApprovalFlowSettings.FlowSubmitConfig, config, revision);
        return true;
    }

    private Task<ISetting> SaveSetting(ApprovalFlowSettings definition, JsonNode? value, string revision)
    {
        var tenant = _uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
        var scopeKey = string.IsNullOrEmpty(tenant) ? null : tenant;
        return _uow.ServiceProvider.GetRequiredService<ISettingService>().SetAsync(definition,
            scopeKey == null ? SettingScopeEnumeration.Global : SettingScopeEnumeration.Tenant,
            scopeKey, value, revision);
    }

    private ApprovalFlow RequireFlow(string id) =>
        _uow.Query<ApprovalFlow>().GetById(id) ?? throw new UserFriendlyException("审批流程不存在或无权访问.");

    private ApprovalFlowNode RequireNode(string id) =>
        _uow.Query<ApprovalFlowNode>().GetById(id) ?? throw new UserFriendlyException("审批节点不存在或无权访问.");

    private void EnsureCreator(ApprovalFlow flow)
    {
        if (flow.CreatorUserId != _uow.ServiceProvider.GetRequiredService<ICurrentUser>().UserId)
            throw new UserFriendlyException("仅流程发起人可执行此操作.");
    }
}
