using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Gql.Attributes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;
using Volo.Abp;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlow : Entity<ApprovalFlow>, ITenantFilteredEntity, IOrgFilteredEntity, IRevisioned
{
    public ApprovalFlow(IApprovalFlowDate data, IUnitOfWork uow)
        : this()
    {
        var inputs = data.Nodes;
        SetDefinition(data.Name, data.Description, inputs.Count);
        AssociatedEntityType = data.AssociatedEntityType;
        AssociatedEntityId = data.AssociatedEntityId;
        var association = CheckAssociation("请同时提供关联对象类型和编号.");
        if (association != null && !typeof(IApproveEntity).IsAssignableFrom(association.Type))
            throw new UserFriendlyException("关联对象类型不支持审批.");

        OrgCode = data.Organization?.Code;
        CreatorUserId = RequireCreator(uow);
        if (association != null)
        {
            var associated = AssociatedEntitySource(uow).FirstOrDefault()
                ?? throw new UserFriendlyException("关联对象不存在或无权访问.");
            if (associated is IRevisioned reviewed) reviewed.RequireRevision(data.AssociatedEntityRevision);
            AssociatedEntityId = associated.Id;
            OrgCode = association.ResolveOrgCode(associated, OrgCode);
        }

        var nodes = string.IsNullOrWhiteSpace(data.TemplateId)
            ? inputs.Select((input, index) => new ApprovalFlowNode(input, index)).ToList()
            : SnapshotTemplate(ApprovalFlowTemplate.RequireForFlowStart(uow, data.TemplateId), inputs, data.TemplateRevision, uow);
        Initialize(uow, nodes, data.FormValues, data.Organization);
    }

    public ApprovalFlow(ApprovalFlowTemplate template, IUnitOfWork uow)
        : this()
    {
        var revision = template.Revision;
        template = ApprovalFlowTemplate.RequireForFlowStart(uow, template.Id);
        if (!string.IsNullOrEmpty(revision)) template.RequireRevision(revision);
        if (template.FormFields.Count != 0)
            throw new UserFriendlyException("该模板包含流程表单, 请使用支持填写流程表单的发起入口.");

        SetDefinition(template.Name, template.Description, template.Nodes.Count);
        CreatorUserId = RequireCreator(uow);
        Initialize(uow, SnapshotTemplate(template, work: uow), []);
    }

    private void SetDefinition(string? name, string? description, int nodeCount)
    {
        if (string.IsNullOrWhiteSpace(name) || nodeCount == 0)
            throw new UserFriendlyException("工作流必须包含审批节点");
        Name = name;
        Description = description;
    }

    private List<ApprovalFlowNode> SnapshotTemplate(ApprovalFlowTemplate template,
        IReadOnlyList<IApprovalFlowNodeData>? inputs = null, string? revision = null, IUnitOfWork? work = null)
    {
        if (!string.IsNullOrEmpty(template.OrgCode))
        {
            if (!string.IsNullOrEmpty(OrgCode) && OrgCode != template.OrgCode)
            {
                // PIMS 宿主契约：关联业务实体（如公司）已解析出流程所属组织时以关联实体为准，模板仅提供节点配置；
                // Geex 宿主沿用 V11 的流程组织与模板一致性强制校验。
                if (ServiceProvider?.GetService<LegacyIdentityBehaviorOptions>()?.Enabled != true)
                    throw new UserFriendlyException("流程所属组织与模板不一致.");
            }
            else if (string.IsNullOrEmpty(OrgCode))
            {
                OrgCode = template.OrgCode;
            }
        }
        var definitions = template.Nodes.OrderBy(node => node.Index).ToList();
        if (inputs != null && inputs.Count > 0)
        {
            if (!string.IsNullOrEmpty(revision)) template.RequireRevision(revision);
            // pims 旧调用传模板 Id 时 nodes 只带审批人等覆盖项（不带模板节点 Id），按位置对齐；显式带 Id 时仍严格核对序列。
            if (inputs.All(input => !string.IsNullOrWhiteSpace(input.Id)) &&
                !definitions.Select(node => node.Id).SequenceEqual(inputs.Select(input => input.Id)))
                throw new UserFriendlyException("审批节点与模板不一致, 请重新选择模板.");
        }

        TemplateId = template.Id;
        TemplateName = template.Name;
        Tags = [.. template.Tags];
        FormFields = template.FormFields.Select(x => x.Copy()).ToList();
        return definitions
            .Select((definition, i) => new ApprovalFlowNode(definition, inputs != null && i < inputs.Count ? inputs[i].AuditUserId : null,
                work?.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true))
            .ToList();
    }

    private void Initialize(IUnitOfWork uow, IReadOnlyList<ApprovalFlowNode> nodes, List<ApprovalFormValue> values,
        OrganizationReference? selected = null)
    {
        FormValues = ApprovalFormValidation.Values(FormFields, values, true);
        ApprovalFormValidation.References(uow, FormFields, FormValues);
        var approvers = nodes.Select(x => x.AuditUserId).Distinct().ToList();
        var recipients = nodes.SelectMany(x => x.CarbonCopyUserIds)
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        // Check the selected record before interpreting membership in a potentially reused code.
        // pims 兼容：OrgCode 旧契约映射为空 Id 的引用时走按编码校验，避免空 Id 引用校验失败。
        if (selected != null && !string.IsNullOrEmpty(selected.Id) && selected.Code == OrgCode) uow.RequireOrganizationReference(selected);
        else if (!string.IsNullOrEmpty(OrgCode)) uow.RequireOrganizationReference(OrgCode);
        ApprovalFormValidation.Users(uow, approvers.Concat(recipients).Append(CreatorUserId), OrgCode);

        // 校验通过后再挂接, 避免调用方捕获异常后提交残缺的流程.
        uow.Attach(this);
        for (var i = 0; i < nodes.Count; i++)
        {
            nodes[i].ApprovalFlowId = Id;
            nodes[i].Index = i;
            uow.Attach(nodes[i]);
        }
        EnsureStakeholder(CreatorUserId, ApprovalFlowOwnershipType.Create);
        foreach (var id in approvers) EnsureStakeholder(id, ApprovalFlowOwnershipType.Participate);
        foreach (var id in recipients) EnsureStakeholder(id, ApprovalFlowOwnershipType.CarbonCopy);
    }

    private static string RequireCreator(IUnitOfWork work)
    {
        var id = work.GetCurrentUser()?.UserId;
        if (string.IsNullOrWhiteSpace(id)) throw new UserFriendlyException("请登录当前租户的账号后发起审批.");
        return id;
    }

    // 一次发起绑定最初输入, 后续编辑流程或更新模板不改变重试的判断依据.
    [BsonElement, BsonIgnoreIfNull] private string? StartRequestNo { get; set; }
    [BsonElement, BsonIgnoreIfNull] private string? StartRequestHash { get; set; }

    internal static async Task<ApprovalFlow> StartStandaloneAsync(IUnitOfWork work, CreateApprovalFlowRequest request)
    {
        var creator = RequireCreator(work);
        var tenant = work.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? "";
        Guid id;
        var rawRequestNo = request.RequestNo.HasValue ? request.RequestNo.Value : null;
        if (!request.RequestNo.HasValue)
        {
            // pims 兼容：GraphQL 省略 requestNo 字段时按新独立审批直接生成；显式传 null/空串仍拒绝。
            id = Guid.NewGuid();
        }
        else if (string.IsNullOrWhiteSpace(rawRequestNo) || !Guid.TryParseExact(rawRequestNo, "D", out id) || id == Guid.Empty)
            throw new UserFriendlyException("独立审批需要有效的发起请求号, 请更新客户端后重新发起.");
        var number = id.ToString("D");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request with
        {
            RequestNo = number,
            FormValues = request.FormValues.OrderBy(value => value.Key, StringComparer.Ordinal).ToList()
        })));

        // 同一 GraphQL 操作中的前一个字段可能还未提交. 已提交的流程始终按当前可见范围读取.
        var context = work.DbContext;
        var existing = context.MemoryDataCache[typeof(ApprovalFlow)].Values.OfType<ApprovalFlow>()
            .SingleOrDefault(x => x.StartRequestNo == number && x.CreatorUserId == creator && (x.TenantCode ?? "") == tenant
                && context.DbDataCache.Get<ApprovalFlow>(x.Id) == null)
            ?? work.Query<ApprovalFlow>().InTenant(tenant).SingleOrDefault(x =>
                x.CreatorUserId == creator && x.StartRequestNo == number);
        if (existing != null)
        {
            if (existing.StartRequestHash != hash)
                throw new UserFriendlyException("该请求号已用于不同内容的申请, 请核对已发起的审批. 如需另行申请, 请重新打开发起窗口.");
            return existing;
        }

        if (!context.SupportTransaction) throw new UserFriendlyException("独立审批需要数据库事务支持.");
        context.RequireDomainEventSuccess = true;
        ApprovalFlow flow;
        try
        {
            flow = work.Create(request);
        }
        catch (Exception error) when (error is UserFriendlyException or WriteConflictException)
        {
            // 已登记的原流程可能因组织范围变化而不可见. 只检查同租户本人的登记, 不返回不可见流程.
            using (context.DisableDataFilters(typeof(IOrgFilteredEntity)))
                if (work.Query<ApprovalFlow>().InTenant(tenant).Any(x =>
                        x.CreatorUserId == creator && x.StartRequestNo == number))
                    throw;
            BusinessException rejected = error switch
            {
                WriteConflictException conflict => conflict,
                RevisionConflictException => new WriteConflictException(WriteConflictReason.RevisionChanged, error.Message),
                _ => new BusinessException(GeexExceptionType.ValidationFailed, error, error.Message)
            };
            throw new RequestNotRegisteredException(number, rejected);
        }
        flow.StartRequestNo = number;
        flow.StartRequestHash = hash;
        await flow.Start();
        return flow;
    }

    public async Task Start()
    {
        if (CheckAssociation() is { } association)
        {
            var entity = this.AssociatedEntity.Value ?? throw new UserFriendlyException("关联对象不存在或无权访问.");
            await LinkPreviousFlow(entity);
            await entity.Submit(association.Type, "审批流自动触发上报.");
        }
        await this.ActiveNode.Start();
        Uow.Create(ActiveNode.Id, ApprovalFlowNodeLogType.FlowCreated, CreatorUserId, "", "发起审批流程");

    }

    private async Task LinkPreviousFlow(IApproveEntity entity)
    {
        if (!Uow.DbContext.SupportTransaction)
            throw new UserFriendlyException("关联流程需要数据库事务支持.");

        // 已按调用者范围核实关联对象. 同一租户的前序流程可能属于其他组织.
        List<ApprovalFlow> existing;
        using (Uow.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity)))
            existing = Uow.Query<ApprovalFlow>().Where(x => x.Id != Id && x.AssociatedEntityType == AssociatedEntityType
                && x.AssociatedEntityId == AssociatedEntityId && (x.ReplacedByFlowId == null || x.ReplacedByFlowId == ""))
                .Take(2).ToList();
        if (existing.Count > 1) throw new UserFriendlyException("该对象存在多个待衔接流程, 请先核对关联记录.");

        var previous = existing.SingleOrDefault();
        if (previous != null)
        {
            if (previous.Status == ApprovalFlowStatus.Finished &&
                await AssociatedEntityType!.CanReplaceFinishedFlow(previous, entity))
                previous.RecordReplacement(Id);
            else
                previous.Archive(Id);
        }

        // 首次发起和重新发起均通过同一个唯一索引裁决并发请求.
        Uow.Attach(new ApprovalFlowAssociation
        {
            Key = $"{AssociatedEntityType!.Value}:{AssociatedEntityId}",
            PreviousFlowId = previous?.Id ?? "",
            FlowId = Id,
        });
    }

    protected ApprovalFlow()
    {
        this.ConfigLazyQuery(x => x.CreatorUser, blob => blob.Id == CreatorUserId, users => blob => users.SelectList(x => x.CreatorUserId).Contains(blob.Id));
        this.ConfigLazyQuery(x => x.Nodes, node => node.ApprovalFlowId == Id, approvalFlows => node => approvalFlows.SelectList(x => x.Id).Contains(node.ApprovalFlowId));
        this.ConfigLazyQuery(x => x.Stakeholders, stakeholder => stakeholder.ApprovalFlowId == Id, approvalFlows => stakeholder => approvalFlows.SelectList(x => x.Id).Contains(stakeholder.ApprovalFlowId));
        this.ConfigLazyQuery(x => x.AssociatedEntity, approveEntity => approveEntity.Id == AssociatedEntityId, approvalFlows => approveEntity => approvalFlows.SelectList(x => x.AssociatedEntityId).Contains(approveEntity.Id),
            () => AssociatedEntitySource(Uow));
    }

    private IQueryable<IApproveEntity> AssociatedEntitySource(IUnitOfWork uow)
    {
        var type = AssociatedEntityType?.Type;
        if (type == null || AssociatedEntityId == null)
            return Enumerable.Empty<IApproveEntity>().AsQueryable();
        var method = typeof(ApprovalFlow).GetMethod(nameof(QueryAssociatedEntity), BindingFlags.Instance | BindingFlags.NonPublic)!.MakeGenericMethod(type);
        return (IQueryable<IApproveEntity>)method.Invoke(this, [uow])!;
    }

    private IQueryable<IApproveEntity> QueryAssociatedEntity<T>(IUnitOfWork uow) where T : IApproveEntity
    {
        // 先按业务实体类型完成查询, 使多态反序列化使用该类型对应的映射.
        return uow.Query<T>().Where(entity => entity.Id == AssociatedEntityId)
            .ToList().Cast<IApproveEntity>().AsQueryable();
    }

    public string? TemplateId { get; set; }
    public string? TemplateName { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<ApprovalFlowFormField> FormFields { get; set; } = [];
    public List<ApprovalFormValue> FormValues { get; set; } = [];
    public DateTimeOffset? ArchivedAt { get; set; }
    public string? ReplacedByFlowId { get; set; }
    [HotChocolate.GraphQLIgnore]
    public string Revision { get; set => field = value ?? ""; } = "";

    public string? Description { get; set; }

    public string Name { get; set; }

    public IQueryable<ApprovalFlowUserRef> Stakeholders => LazyQuery(() => Stakeholders);
    public IQueryable<ApprovalFlowNode> Nodes => LazyQuery(() => Nodes).OrderBy(x=>x.Index);
    public string? CreatorUserId { get; set; }
    public Lazy<User> CreatorUser => LazyQuery(() => CreatorUser);
    public ApprovalFlowStatus Status { get; set; }
    public int ActiveIndex { get; set; }

    [AutoBatchLoadDependsOn(nameof(Nodes))]
    public ApprovalFlowNode? ActiveNode => Nodes.FirstOrDefault(x => x.Index == ActiveIndex);

    public string? OrgCode { get; set; }

    [AutoBatchLoadDependsOn(nameof(Nodes))]
    public bool CanEdit => CanEditForm && ActiveIndex == 0 && ActiveNode?.IsCompleted == false;

    public bool CanEditForm => Status == ApprovalFlowStatus.Processing && !string.IsNullOrWhiteSpace(CreatorUserId)
        && CreatorUserId == ServiceProvider.GetRequiredService<ICurrentUser>().UserId;

    /// <summary>pims 旧签名：不传流程版本时取当前流程版本（保存期仍有乐观锁）。</summary>
    public void SaveForm(List<ApprovalFormValue> values) => SaveForm(Revision ?? "", values);

    public void SaveForm(string revision, List<ApprovalFormValue> values)
    {
        RequireRevision(revision);
        if (!CanEditForm) throw new UserFriendlyException("仅流程发起人可在办理期间修改流程表单.");
        var validated = ApprovalFormValidation.Values(FormFields, values, true);
        ApprovalFormValidation.References(Uow, FormFields, validated);
        foreach (var field in FormFields.Where(x => !x.AllowEdit))
        {
            var previous = FormValues.FirstOrDefault(x => x.Key == field.Key)?.Values ?? [];
            var proposed = validated.FirstOrDefault(x => x.Key == field.Key)?.Values ?? [];
            if (!previous.SequenceEqual(proposed))
                throw new UserFriendlyException($"{field.Name} 在创建后只读.");
        }
        FormValues = validated;
        this.MarkRevisionChanged();
        var node = ActiveNode ?? Nodes.First();
        Uow.Create(node.Id, ApprovalFlowNodeLogType.Edit, CreatorUserId, "", "更新流程表单");
    }

    public ApprovalFlowUserRef? EnsureStakeholder(string? userId, ApprovalFlowOwnershipType ownershipType)
    {
        if (userId.IsNullOrEmpty())
        {
            return null;
        }

        var existing = this.Stakeholders.FirstOrDefault(x => x.UserId == userId && x.OwnershipType == ownershipType);
        if (existing != null)
        {
            return existing;
        }

        var stakeholder = Uow.Attach(new ApprovalFlowUserRef(this.Id, userId!, ownershipType));
        this.MarkRevisionChanged();
        return stakeholder;
    }

    private async Task ClaimAssociatedTransition(ApprovalFlowStatus next)
    {
        var work = Uow.DbContext;
        var original = work.DbDataCache.Get<ApprovalFlow>(Id);
        if (original is null) return;

        // 先取得流程写入权, 避免并发关闭和终审分别触发关联业务.
        var filter = Builders<ApprovalFlow>.Filter;
        var version = RevisionFilter.For<ApprovalFlow>(original.Revision);
        var match = filter.Eq(x => x.Id, Id) & filter.Eq(x => x.Status, ApprovalFlowStatus.Processing) & version;
        try
        {
            var result = await work.Collection<ApprovalFlow>().UpdateOneAsync(work.Session, match,
                Builders<ApprovalFlow>.Update.Set(x => x.Status, next));
            if (result.MatchedCount == 0) throw new RevisionConflictException(typeof(ApprovalFlow), Id, original.Revision);
        }
        catch (MongoException ex) when (ex is MongoCommandException { Code: 112 } or MongoWriteException { WriteError.Code: 112 })
        {
            throw new RevisionConflictException(typeof(ApprovalFlow), Id, original.Revision, ex);
        }
    }

    private async Task ApplyAssociatedTransition(ApprovalFlowAssociatedEntityType association, ApprovalFlowStatus next)
    {
        try
        {
            await ClaimAssociatedTransition(next);
            var entity = AssociatedEntity.Value ?? throw new UserFriendlyException("关联对象不存在或无权访问.");
            switch (next)
            {
                case ApprovalFlowStatus.Finished:
                    await entity.Approve(association.Type, "审批流自动触发审批通过");
                    await association.OnApprove(entity);
                    break;
                case ApprovalFlowStatus.Closed:
                    await entity.UnSubmit(association.Type, "审批流程已关闭.");
                    await association.OnClose(entity);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(next));
            }
        }
        catch
        {
            // 业务回调发生在保存前, 调用方捕获异常后也不能提交已办理的节点或关联对象.
            await Uow.DbContext.AbortTransactionAsync();
            throw;
        }
    }

    public async Task Finish()
    {
        var nodes = Nodes.ToList();
        if (Status != ApprovalFlowStatus.Processing || nodes.Any(node => !node.IsCompleted))
            throw new UserFriendlyException("全部有效节点通过后才能完成流程.");
        var association = CheckAssociation();
        if (association != null)
        {
            if (!Uow.DbContext.TryEnsureTransaction())
                throw new UserFriendlyException("关联流程需要数据库事务支持.");
            Uow.DbContext.RequireDomainEventSuccess = true;
        }
        Status = ApprovalFlowStatus.Finished;
        if (association != null)
            await ApplyAssociatedTransition(association, ApprovalFlowStatus.Finished);
        this.AddDomainEvent(new ApprovalFlowFinishEvent(this, this.Id));
        Uow.Create(nodes.OrderBy(x => x.Index).Last().Id, ApprovalFlowNodeLogType.FlowFinished,
            ServiceProvider.GetRequiredService<ICurrentUser>().UserId, "", "审批流程已完成");
    }
    /// <summary>
    /// 关联的实体对象
    /// </summary>
    public Lazy<IApproveEntity?> AssociatedEntity => LazyQuery(() => AssociatedEntity);
    /// <summary>
    /// 关联的实体对象类型
    /// </summary>
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
    /// <summary>
    /// 流程将空白编号视为 <see langword="null"/>. 识别发起重试时仍按首次请求的原始输入比较.
    /// </summary>
    public string? AssociatedEntityId { get; set => field = NormalizeAssociationId(value); }

    private static string? NormalizeAssociationId(string? id) => string.IsNullOrWhiteSpace(id) ? null : id;

    internal ApprovalFlowAssociatedEntityType? CheckAssociation(string message = "流程关联对象信息不完整.")
    {
        if ((AssociatedEntityType is null) != (AssociatedEntityId is null))
            throw new UserFriendlyException(message);
        return AssociatedEntityType;
    }

    [AutoBatchLoadDependsOn(nameof(AssociatedEntity))]
    public ApprovalFlowEntitySummary? AssociatedEntitySummary => AssociatedEntityType != null && AssociatedEntity.Value is { } entity
        ? AssociatedEntityType.Summarize(this, entity) : null;

    public async Task CloseAsync(string nodeId, string? revision = null)
    {
        // pims 兼容：旧调用不传 revision 时取当前流程版本（保存期仍有乐观锁兜底）。
        RequireRevision(revision ?? Revision ?? "");
        var node = ActiveNode;
        if (node == null || node.Id != nodeId || !node.CanOperate
            || !node.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Started))
            throw new UserFriendlyException("仅当前激活节点的审批人可关闭流程.");
        var association = CheckAssociation();
        if (association != null)
        {
            var associated = AssociatedEntity.Value ?? throw new UserFriendlyException("关联对象不存在或无权访问.");
            if (associated.ApproveStatus != ApproveStatus.Submitted)
                throw new UserFriendlyException("关联对象当前不处于已上报状态.");
        }
        var work = Uow.DbContext;
        // 关闭回调可能直接写入关联对象, 因此先开启事务.
        if (!work.TryEnsureTransaction())
            throw new UserFriendlyException("关闭审批流程需要数据库事务支持.");
        work.RequireDomainEventSuccess = true;
        if (association != null)
            await ApplyAssociatedTransition(association, ApprovalFlowStatus.Closed);
        Status = ApprovalFlowStatus.Closed;
        ArchivedAt = DateTimeOffset.UtcNow;
        Uow.Create(node.Id, ApprovalFlowNodeLogType.FlowClosed,
            ServiceProvider.GetRequiredService<ICurrentUser>().UserId, "", "关闭审批流程并归档");
        AddDomainEvent(new ApprovalFlowClosedEvent(this, Id));
    }

    public void Archive(string replacementId)
    {
        if (Status != ApprovalFlowStatus.Closed)
            throw new UserFriendlyException("该对象已有关联审批流程.");
        RecordReplacement(replacementId);
    }

    private void RecordReplacement(string replacementId)
    {
        if (!string.IsNullOrEmpty(ReplacedByFlowId))
            throw new UserFriendlyException("该流程已有替代流程.");
        if (string.IsNullOrWhiteSpace(replacementId) || replacementId == Id)
            throw new UserFriendlyException("请指定有效的替代流程.");
        ArchivedAt ??= DateTimeOffset.UtcNow;
        ReplacedByFlowId = replacementId;
        Uow.Create((ActiveNode ?? Nodes.First()).Id, ApprovalFlowNodeLogType.FlowArchived,
            ServiceProvider.GetRequiredService<ICurrentUser>().UserId, "", "重新上报后归档, 替代流程: " + replacementId);
    }

    public ApprovalFlow InsertNode(int index, ApprovalFlowNode approvalflowNode)
    {
        foreach (var node in this.Nodes.Where(x => x.Index > index))
        {
            node.Index += 1;
        }
        approvalflowNode.Index = index + 1;
        approvalflowNode.ApprovalFlowId = this.Id;
        return this;
    }

    public struct DynamicFieldMeta
    {
        public string Name { get; set; }
        public string Value { get; set; }
    }

    /// <inheritdoc />
    public string? TenantCode { get; set; }

    internal void RequireRevision(string? revision)
    {
        if (revision != Revision)
            throw new RevisionConflictException(typeof(ApprovalFlow), Id, revision);
    }

    [AutoBatchLoadDependsOn(nameof(Nodes))]
    public List<string> RejectTargetNodeIds => ReviewPath().Select(node => node.Id).ToList();

    internal List<ApprovalFlowNode> ReviewPath()
    {
        if (Status != ApprovalFlowStatus.Processing) return [];
        return Nodes.BatchLoad(node => node.RejectionLogs).ToList()
            .Where(node => node.Index <= ActiveIndex && node.IsEffective).ToList();
    }

    public void Edit(EditApprovalFlowRequest request)
    {
        if (Id != request.Id) throw new UserFriendlyException("审批流程与编辑对象不一致.");
        RequireRevision(request.Revision ?? Revision ?? "");
        if (!CanEdit) throw new UserFriendlyException("当前流程状态不支持修改基础配置.");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new UserFriendlyException("请填写流程名称.");
        var nodes = Nodes.ToList();
        if (request.Nodes.Count != nodes.Count || request.Nodes.Select(x => x.Id).Distinct().Count() != nodes.Count
            || nodes.Any(node => !request.Nodes.Any(x => x.Id == node.Id && x.Index == node.Index)))
            throw new UserFriendlyException("流程实例的节点结构已确定, 请保持节点及顺序.");
        foreach (var node in request.Nodes)
        {
            ApprovalFlowNode.RequireName(node.Name, node.Index!.Value);
            ApprovalFlowNode.RequireApprover(node.AuditUserId);
        }
        ApprovalFormValidation.Users(Uow, request.Nodes.Select(x => x.AuditUserId).Concat(request.Nodes.SelectMany(x => x.CarbonCopyUserIds ?? [])), OrgCode);
        if ((request.AssociatedEntityType != null && request.AssociatedEntityType != AssociatedEntityType)
            || (request.AssociatedEntityId != null && NormalizeAssociationId(request.AssociatedEntityId) != AssociatedEntityId))
            throw new UserFriendlyException("流程创建后关联对象保持固定.");
        var active = ActiveNode!;
        var activeInput = request.Nodes.Single(node => node.Id == active.Id);
        var replacement = activeInput.AuditUserId == active.AuditUserId ? active : active.Reassign(activeInput.AuditUserId!);
        Name = request.Name;
        Description = request.Description;
        foreach (var (original, requestNode) in nodes.Join(request.Nodes, l => l.Id, r => r.Id, (l, r) => (l, r)))
        {
            var node = original.Id == active.Id ? replacement : original;
            node.Edit(requestNode);
            EnsureStakeholder(node.AuditUserId, ApprovalFlowOwnershipType.Participate);
            foreach (var userId in node.CarbonCopyUserIds) EnsureStakeholder(userId, ApprovalFlowOwnershipType.CarbonCopy);
        }
    }
}

public class ApprovalFlowAssociatedEntityType : Enumeration<ApprovalFlowAssociatedEntityType>
{
    public Type Type { get; }

    public virtual AppPermission? StartPermission => null;
    public virtual Task<bool> CanReplaceFinishedFlow(ApprovalFlow previous, IApproveEntity entity) => Task.FromResult(false);
    /// <summary>在流程事务内, 关联实体撤回上报后执行附加业务.</summary>
    protected internal virtual Task OnClose(IApproveEntity entity) => Task.CompletedTask;
    /// <summary>在流程事务内, 关联实体审批通过后执行附加业务.</summary>
    protected internal virtual Task OnApprove(IApproveEntity entity) => Task.CompletedTask;
    public virtual string? ResolveOrgCode(IApproveEntity entity, string? requestedOrgCode)
        => entity is IOrgFilteredEntity scoped ? scoped.OrgCode : requestedOrgCode;
    public virtual ApprovalFlowEntitySummary Summarize(ApprovalFlow flow, IApproveEntity entity) => new()
    {
        Id = entity.Id, Name = entity.Id, TypeName = Value,
        // 关联对象可以再次发起审批, 历史结论只由这次流程确定.
        ApproveStatus = flow.Status switch
        {
            ApprovalFlowStatus.Finished => ApproveStatus.Approved,
            ApprovalFlowStatus.Closed => ApproveStatus.Default,
            ApprovalFlowStatus.Processing => ApproveStatus.Submitted,
            _ => throw new ArgumentOutOfRangeException(nameof(flow.Status)),
        },
    };

    /// <inheritdoc />
    public ApprovalFlowAssociatedEntityType(string value, Type type) : base(value)
    {
        Type = type;
    }

    public static ApprovalFlowAssociatedEntityType Object { get; } = new(nameof(Object), typeof(object));
}

public class ApprovalFlowEntitySummary
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TypeName { get; set; } = "";
    public ApproveStatus ApproveStatus { get; set; }
    public string? DetailUrl { get; set; }
}

public enum ApprovalFlowStatus
{
    Processing = 0,
    Finished = 1,
    Closed = 2
}
