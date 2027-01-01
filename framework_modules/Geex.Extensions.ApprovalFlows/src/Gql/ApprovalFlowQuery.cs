using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.Json;
using Geex.Extensions.Settings;
using Microsoft.Extensions.DependencyInjection;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;
using MongoDB.Bson;

namespace Geex.Extensions.ApprovalFlows.Gql;

public class ApprovalFlowQuery : QueryExtension<ApprovalFlowQuery>
{
    protected override void Configure(IObjectTypeDescriptor<ApprovalFlowQuery> descriptor)
    {
        descriptor.Field(x => x.FlowConfig()).Authorize(ApprovalFlowPermission.QueryFlowConfig);
        descriptor.Field(x => x.ApprovalFlow(default))
            .UseOffsetPaging<ObjectType<ApprovalFlow>>()
            .UseFiltering<ApprovalFlow>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.CreatedOn);
                x.Field(y => y.ModifiedOn);
                x.Field(y => y.TenantCode);
                x.Field(y => y.TemplateId);
                x.Field(y => y.TemplateName);
                x.Field(y => y.Tags);
                x.Field(y => y.FormFields);
                x.Field(y => y.FormValues);
                x.Field(y => y.ArchivedAt);
                x.Field(y => y.ReplacedByFlowId);
                x.Field(y => y.Description);
                x.Field(y => y.Name);
                x.Field(y => y.CreatorUserId);
                x.Field(y => y.Status);
                x.Field(y => y.ActiveIndex);
                x.Field(y => y.OrgCode);
                x.Field(y => y.AssociatedEntityType);
                x.Field(y => y.AssociatedEntityId);
                x.PostFilterField(y => y.CanEditForm);
                x.PostFilterField(y => y.CanEdit);
            })
            .UseSorting<ApprovalFlow>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.CreatedOn);
                x.Field(y => y.ModifiedOn);
                x.Field(y => y.TenantCode);
                x.Field(y => y.TemplateId);
                x.Field(y => y.TemplateName);
                x.Field(y => y.ArchivedAt);
                x.Field(y => y.ReplacedByFlowId);
                x.Field(y => y.Description);
                x.Field(y => y.Name);
                x.Field(y => y.CreatorUserId);
                x.Field(y => y.Status);
                x.Field(y => y.ActiveIndex);
                x.Field(y => y.OrgCode);
                x.Field(y => y.AssociatedEntityType);
                x.Field(y => y.AssociatedEntityId);
            });
        descriptor.Field(x => x.ApprovalFlowTemplate(default))
            .UseOffsetPaging<ObjectType<ApprovalFlowTemplate>>()
            .UseFiltering<ApprovalFlowTemplate>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.CreatedOn);
                x.Field(y => y.ModifiedOn);
                x.Field(y => y.TenantCode);
                x.Field(y => y.CreatorUserId);
                x.Field(y => y.Name);
                x.Field(y => y.Description);
                x.Field(y => y.Nodes);
                x.Field(y => y.OrgCode);
                x.Field(y => y.Tags);
                x.Field(y => y.FormFields);
            })
            .UseSorting<ApprovalFlowTemplate>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.CreatedOn);
                x.Field(y => y.ModifiedOn);
                x.Field(y => y.TenantCode);
                x.Field(y => y.CreatorUserId);
                x.Field(y => y.Name);
                x.Field(y => y.Description);
                x.Field(y => y.OrgCode);
            });
        base.Configure(descriptor);
    }

    private readonly IUnitOfWork _uow;

    public ApprovalFlowQuery(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task<IQueryable<ApprovalFlow>> ApprovalFlow(QueryApprovalFlowRequest? request)
    {
        request ??= new QueryApprovalFlowRequest();
        var result = _uow.Query<ApprovalFlow>()
            .WhereIf(!string.IsNullOrWhiteSpace(request.Tag), x => x.Tags.Contains(request.Tag))
            .WhereIf(request.StartTime.HasValue, x => x.CreatedOn >= request.StartTime)
            .WhereIf(request.EndTime.HasValue, x => x.CreatedOn <= request.EndTime)
            .WhereIf(!string.IsNullOrEmpty(request.TemplateId), x => x.TemplateId == request.TemplateId)
            .WhereIf(!string.IsNullOrEmpty(request.CreatorUserId), x => x.CreatorUserId == request.CreatorUserId)
            .WhereIf(request.Status != default, x => x.Status == request.Status)
            .WhereIf(request.Archived == true, x => x.ArchivedAt != null)
            .WhereIf(request.Archived == false, x => x.ArchivedAt == null);
        if (!string.IsNullOrWhiteSpace(request.ActiveAuditUserId))
            result = result.ForActiveAuditor(_uow, request.ActiveAuditUserId);
        if (!string.IsNullOrWhiteSpace(request.StakeholderUserId))
            result = result.ForStakeholder(_uow, request.StakeholderUserId);
        return result;
    }

    public ApprovalFlow? ApprovalFlowById(string id) => _uow.Query<ApprovalFlow>().GetById(id);

    public async Task<string> FlowConfig() => (await FlowSubmitGate.GetConfiguration(_uow)).ToJsonString();

    public async Task<string> FlowSubmitConfig() => (await FlowSubmitGate.GetConfiguration(_uow)).ToJsonString();

    public ApprovalFlow? ApprovalFlowByEntity(ApprovalFlowAssociatedEntityType entityType, string entityId)
    {
        if (ObjectId.TryParse(entityId, out var objectId)) entityId = objectId.ToString();
        return _uow.Query<ApprovalFlow>().SingleOrDefault(x => x.AssociatedEntityType == entityType
            && x.AssociatedEntityId == entityId && x.ArchivedAt == null);
    }

    public async Task<List<string>> ApprovalFlowTags()
    {
        var setting = await _uow.ServiceProvider.GetRequiredService<ISettingService>().GetSetting(ApprovalFlowSettings.Tags);
        return setting?.Value?.Deserialize<List<string>>() ?? [];
    }

    public async Task<IQueryable<ApprovalFlowTemplate>> ApprovalFlowTemplate(QueryApprovalFlowTemplateRequest? request)
    {
        request ??= new QueryApprovalFlowTemplateRequest();
        var result = _uow.Query<ApprovalFlowTemplate>()
            .WhereIf(!string.IsNullOrWhiteSpace(request.Name), x => x.Name.Contains(request.Name))
            .WhereIf(!string.IsNullOrWhiteSpace(request.Tag), x => x.Tags.Contains(request.Tag))
            .WhereIf(request.StartTime.HasValue, x => x.CreatedOn >= request.StartTime)
            .WhereIf(request.EndTime.HasValue, x => x.CreatedOn <= request.EndTime)
            .WhereIf(!string.IsNullOrEmpty(request.CreatorUserId), x => x.CreatorUserId == request.CreatorUserId)
            .WhereIf(request.OrgCode != default, x => x.OrgCode == request.OrgCode);
        return result;
    }

    public ApprovalFlowTemplate? ApprovalFlowTemplateById(string id) => _uow.Query<ApprovalFlowTemplate>().GetById(id);
}
