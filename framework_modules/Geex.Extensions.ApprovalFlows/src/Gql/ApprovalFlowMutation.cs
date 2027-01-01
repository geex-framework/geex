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
using HotChocolate;
using HotChocolate.Types;

namespace Geex.Extensions.ApprovalFlows.Gql;

// pims 兼容壳（壳 3）：保留旧平铺参数契约，revision 一律可选。
// 省略 revision 时回退为服务端当前流程/设置版本（等同于不做快照断言），
// 数据库提交时仍由 V11 RevisionSaveInterceptor 乐观锁拦截并发覆盖；
// 前端逐步改传 revision 后可获得“打开页面快照版本”防陈旧覆盖能力（渐进增强）。
public class ApprovalFlowMutation : MutationExtension<ApprovalFlowMutation>
{
    public Task<bool> DeleteApprovalFlowTemplate(RevisionTarget[]? targets = null, string[]? ids = null)
    {
        if (targets is { Length: > 0 })
            return _uow.DeleteReviewedAsync<ApprovalFlowTemplate>(targets);
        if (ids is { Length: > 0 })
        {
            // pims 旧契约仅传 ids：以当前可见模板的当前版本作为快照执行同一套复核删除。
            var templates = _uow.Query<ApprovalFlowTemplate>().Where(x => ids.Contains(x.Id)).ToArray();
            return _uow.DeleteReviewedAsync<ApprovalFlowTemplate>(
                templates.Select(x => new RevisionTarget(x.Id, x.Revision ?? "")).ToArray());
        }
        throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择要删除的模板.");
    }

    protected override void Configure(IObjectTypeDescriptor<ApprovalFlowMutation> descriptor)
    {
        descriptor.Field(x => x.DeleteApprovalFlowTemplate(default!, default!)).Authorize();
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

    public async Task<bool> CloseApprovalFlow(string nodeId, string? revision = null)
    {
        var node = RequireNode(nodeId);
        await node.ApprovalFlow.Value.CloseAsync(nodeId, revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return true;
    }

    public async Task<bool> FinishApprovalFlow(string id, string? revision = null)
    {
        var entity = RequireFlow(id);
        EnsureCreator(entity);
        entity.RequireRevision(revision ?? entity.Revision ?? "");
        await entity.Finish();
        return true;
    }

    public async Task<ApprovalFlowNode> ApproveApprovalFlowNode(ApproveApprovalFlowNodeRequest? request = null,
        string? nodeId = null, string? message = null, string? revision = null,
        Optional<List<ApprovalFormValue>?> values = default)
    {
        // 双形态兼容：V11 传 request 对象；pims 传平铺 nodeId/message（未传 values 时沿用已保存表单）。
        if (request is null)
        {
            var flatNode = RequireNode(nodeId!);
            request = new ApproveApprovalFlowNodeRequest
            {
                NodeId = nodeId!,
                Message = message ?? "",
                Revision = revision ?? flatNode.ApprovalFlow.Value.Revision ?? "",
                Values = values,
            };
        }
        var node = RequireNode(request.NodeId);
        await node.Approve(request);
        return node;
    }

    public async Task<ApprovalFlowNode> WithdrawApprovalFlowNode(string nodeId, string? revision = null)
    {
        var node = RequireNode(nodeId);
        await node.Withdraw(revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return node;
    }

    public async Task<ApprovalFlowNode> RejectApprovalFlowNode(string nodeId, string message, string targetNodeId, string? revision = null)
    {
        var node = RequireNode(nodeId);
        await node.BulkReject(message, targetNodeId, revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return node;
    }

    public async Task<ApprovalFlowNode> ConsultApprovalFlowNode(string nodeId, string userId, string message, string? revision = null)
    {
        var node = RequireNode(nodeId);
        await node.Consult(userId, message, revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return node;
    }

    public async Task<ApprovalFlowNode> TransferApprovalFlowNode(string nodeId, string userId, string? revision = null)
    {
        var node = RequireNode(nodeId);
        await node.Transfer(userId, revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return node;
    }

    public async Task<ApprovalFlowNode> CarbonCopyApprovalFlowNode(string nodeId, string? userId = null,
        List<string>? userIds = null, string? revision = null)
    {
        var node = RequireNode(nodeId);
        // pims 旧契约为单个 userId，V11 为 userIds 列表，两者皆兼容。
        var recipients = userIds is { Count: > 0 }
            ? userIds
            : !string.IsNullOrWhiteSpace(userId)
                ? new List<string> { userId }
                : throw new UserFriendlyException("请选择抄送人.");
        await node.CarbonCopy(recipients, revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return node;
    }

    public ApprovalFlowNode ReplyApprovalFlowNode(string nodeId, string message, string? consultationId = null)
    {
        var node = RequireNode(nodeId);
        // pims 旧契约不传 consultationId：取当前用户待回复的征询（含存量单征询的 LegacyReply 场景）。
        node.Reply(consultationId ?? node.PendingConsultationId ?? "", message);
        return node;
    }

    public async Task<bool> MarkApprovalFlowNodeViewed(string nodeId)
    {
        var node = RequireNode(nodeId);
        node.MarkAsViewed();
        return true;
    }

    // pims 旧入口别名。
    public async Task<bool> MarkNodeAsViewed(string nodeId)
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

    public ApprovalFlow SaveApprovalFlowForm(string id, List<ApprovalFormValue> values, string? revision = null)
    {
        var flow = RequireFlow(id);
        flow.SaveForm(revision ?? flow.Revision ?? "", values);
        return flow;
    }

    public ApprovalFlowNode SaveApprovalFlowNodeForm(string nodeId, List<ApprovalFormValue> values, string? revision = null)
    {
        var node = RequireNode(nodeId);
        node.SaveForm(revision ?? node.ApprovalFlow.Value.Revision ?? "", values);
        return node;
    }

    public async Task<ApprovalFlowNode> ConsultApprovalFlowNodeUsers(string nodeId, List<string> userIds, string message, string? revision = null)
    {
        var node = RequireNode(nodeId);
        await node.ConsultUsers(userIds, message, revision ?? node.ApprovalFlow.Value.Revision ?? "");
        return node;
    }

    public async Task<List<string>> SaveApprovalFlowTags(List<string> tags, string? revision = null)
    {
        // pims 口径保留：分类去空白、拒绝空项与重复。
        var normalized = tags.Select(x => x.Trim()).ToList();
        if (normalized.Any(string.IsNullOrWhiteSpace) || normalized.Distinct().Count() != normalized.Count)
            throw new UserFriendlyException("流程分类不能为空或重复.");
        var setting = await SaveSetting(ApprovalFlowSettings.Tags, JsonSerializer.SerializeToNode(normalized), revision);
        return setting.Value!.Deserialize<List<string>>()!;
    }

    public async Task<bool> SaveFlowConfig(string value, string? revision = null)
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

    private Task<ISetting> SaveSetting(ApprovalFlowSettings definition, JsonNode? value, string? revision)
    {
        var tenant = _uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
        var scopeKey = string.IsNullOrEmpty(tenant) ? null : tenant;
        // expectedRevision 为 null 时 SettingHandler 不做快照断言，提交期仍有乐观锁兜底。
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
