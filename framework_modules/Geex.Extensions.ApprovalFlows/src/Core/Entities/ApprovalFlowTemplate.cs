using System;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.MultiTenant;
using Geex.Storage;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;
using Geex.Extensions.ApprovalFlows.Requests;
using Volo.Abp;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlowTemplate : Entity<ApprovalFlowTemplate>, ITenantFilteredEntity, IOrgFilteredEntity, IRevisioned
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

    [HotChocolate.GraphQLIgnore]
    public string Revision { get; set => field = value ?? ""; } = "";
    public string? TenantCode { get; set; }
    public string? CreatorUserId { get; set; }
    public Lazy<IUser> CreatorUser => this.LazyQuery(() => CreatorUser);
    public string Name { get; set; }
    public string Description { get; set => field = value ?? ""; } = "";
    public List<ApprovalFlowNodeTemplate> Nodes { get; set; } = new List<ApprovalFlowNodeTemplate>();
    public string? OrgCode { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<ApprovalFlowFormField> FormFields { get; set; } = [];

    internal static ApprovalFlowTemplate RequireVisible(IUnitOfWork work, string id)
        => work.Query<ApprovalFlowTemplate>().GetById(id)
            ?? throw new UserFriendlyException("审批流模板不存在或无权访问.");

    internal void RequireRevision(string? revision)
    {
        if (revision != Revision)
            throw new RevisionConflictException(typeof(ApprovalFlowTemplate), Id, revision ?? "");
    }

    public void Edit(EditApprovalFlowTemplateRequest request)
    {
        if (Id != request.Id) throw new UserFriendlyException("审批模板与编辑对象不一致.");
        RequireRevision(request.Revision);
        Apply(request, Uow);
    }

    private void Apply(IApprovalFlowTemplateDate data, IUnitOfWork work)
    {
        var definitions = data.ApprovalFlowNodeTemplates;
        if (string.IsNullOrWhiteSpace(data.Name) || definitions is not { Count: > 0 }
            || definitions.Any(x => string.IsNullOrWhiteSpace(x?.Name)))
            throw new UserFriendlyException("请填写模板名称并配置有效的审批节点.");

        var fields = data.FormFields ?? [];
        ApprovalFormValidation.Definitions(fields);
        var nodes = definitions.Select((x, i) => new ApprovalFlowNodeTemplate(x, i)).ToList();
        if (nodes.Select(node => node.Id).Distinct().Count() != nodes.Count)
            throw new UserFriendlyException("审批节点标识重复, 请重新配置模板.");

        var orgCode = data.OrgCode ?? data.Organization?.Code;
        var users = nodes.Select(x => x.AuditUserId).Concat(nodes.SelectMany(x => x.CarbonCopyUserIds));
        if (orgCode != null)
        {
            var actor = work.GetCurrentUser()?.UserId;
            if (string.IsNullOrEmpty(actor)) throw new UserFriendlyException("请登录后维护组织审批模板.");
            users = users.Append(actor);
        }
        if (data.Organization != null) work.RequireOrganizationReference(data.Organization, OrgCode);
        ApprovalFormValidation.Users(work, users, orgCode);

        Tags = data.Tags?.Distinct().ToList() ?? [];
        FormFields = fields.Select(x => x.Copy()).ToList();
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
        var fields = data.FormFields ?? [];
        ApprovalFormValidation.Definitions(fields);
        this.FormFields = fields.Select(x => x.Copy()).ToList();
        this.AuditUserId = data.AuditUserId;
        this.Description = data.Description;
        this.Id = string.IsNullOrWhiteSpace(data.Id) ? Guid.NewGuid().ToString("N") : data.Id;
        this.AuditRole = data.AuditRole;
        this.Name = data.Name;
        this.Index = i;
        this.CarbonCopyUserIds = data.CarbonCopyUserIds?.ToList() ?? [];
    }

    public string Id { get; set; }
    public string? AuditUserId { get; set; }
    public string? Description { get; set; }
    public List<ApprovalFormField> FormFields { get; set; } = [];
    public string AuditRole { get; set => field = value ?? ""; } = "";
    public List<string> CarbonCopyUserIds { get; set; } = new List<string>();
    public int Index { get; set; }
    public string Name { get; set; }
}
