using System;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.MultiTenant;
using Geex.Storage;
using Volo.Abp;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlowTemplate : Entity<ApprovalFlowTemplate>, ITenantFilteredEntity, IOrgFilteredEntity
{
    protected ApprovalFlowTemplate()
    {
        ConfigLazyQuery(x => x.CreatorUser, x => x.Id == this.CreatorUserId, templates => user => templates.SelectList(x => x.CreatorUserId).Contains(user.Id));
    }
    public ApprovalFlowTemplate(IApprovalFlowTemplateDate data, IUnitOfWork uow)
        : this()
    {
        Apply(data, uow);
        CreatorUserId = uow.GetCurrentUser()?.UserId;
        uow.Attach(this);
    }

    public string? TenantCode { get; set; }
    public string? CreatorUserId { get; set; }
    public Lazy<IUser> CreatorUser => this.LazyQuery(() => CreatorUser);
    public string Name { get; set; }
    public string Description { get; set; }
    public List<ApprovalFlowNodeTemplate> Nodes { get; set; } = new List<ApprovalFlowNodeTemplate>();
    public string? OrgCode { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<ApprovalFlowFormField> FormFields { get; set; } = [];

    internal static ApprovalFlowTemplate RequireVisible(IUnitOfWork work, string id)
        => work.Query<ApprovalFlowTemplate>().GetById(id)
            ?? throw new UserFriendlyException("审批流模板不存在或无权访问.");

    public void Edit(IApprovalFlowTemplateDate request) => Apply(request, Uow);

    private void Apply(IApprovalFlowTemplateDate data, IUnitOfWork work)
    {
        if (string.IsNullOrWhiteSpace(data.Name) || data.ApprovalFlowNodeTemplates.Count == 0
            || data.ApprovalFlowNodeTemplates.Any(x => string.IsNullOrWhiteSpace(x.Name)))
            throw new UserFriendlyException("请填写模板名称并配置有效的审批节点.");

        var orgCode = string.IsNullOrWhiteSpace(data.OrgCode) ? null : data.OrgCode;
        var users = data.ApprovalFlowNodeTemplates.Select(x => x.AuditUserId)
            .Concat(data.ApprovalFlowNodeTemplates.SelectMany(x => x.CarbonCopyUserIds));
        if (orgCode != null)
        {
            var actor = work.GetCurrentUser()?.UserId;
            if (string.IsNullOrEmpty(actor)) throw new UserFriendlyException("请登录后维护组织审批模板.");
            users = users.Append(actor);
        }
        ApprovalFormValidation.Users(work, users, orgCode);
        ApprovalFormValidation.Definitions(data.FormFields);
        var nodes = data.ApprovalFlowNodeTemplates.Select((x, i) => new ApprovalFlowNodeTemplate(x, i)).ToList();
        if (orgCode != null && orgCode != OrgCode) work.RequireOrganizationReference(orgCode);

        Tags = data.Tags.Distinct().ToList();
        FormFields = data.FormFields.Select(x => x.Copy()).ToList();
        Name = data.Name;
        Description = data.Description;
        OrgCode = orgCode;
        Nodes = nodes;
    }
}

public class ApprovalFlowNodeTemplate
{
    [Obsolete("仅供EF内部使用", true)]
    public ApprovalFlowNodeTemplate()
    {

    }
    public ApprovalFlowNodeTemplate(IApprovalFlowNodeTemplateData data, int i)
    {
        ApprovalFormValidation.Definitions(data.FormFields);
        this.FormFields = data.FormFields.Select(x => x.Copy()).ToList();
        this.AuditUserId = data.AuditUserId;
        this.Description = data.Description;
        this.Id = string.IsNullOrWhiteSpace(data.Id) ? Guid.NewGuid().ToString("N") : data.Id;
        this.AuditRole = data.AuditRole;
        this.Name = data.Name;
        this.Index = i;
        this.CarbonCopyUserIds = data.CarbonCopyUserIds.ToList();
    }

    public string Id { get; set; }
    public string? AuditUserId { get; set; }
    public string? Description { get; set; }
    public List<ApprovalFormField> FormFields { get; set; } = [];
    public string AuditRole { get; set; }
    public List<string> CarbonCopyUserIds { get; set; } = new List<string>();
    public int Index { get; set; }
    public string Name { get; set; }
}
