using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;
using Geex.Gql.Attributes;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Entities;
using Volo.Abp;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlowNode : Entity<ApprovalFlowNode>, IRevisioned
{
    protected ApprovalFlowNode()
    {
        ConfigLazyQuery(x => x.ChatLogs, nodeLog => nodeLog.ApprovalFlowNodeId == Id, nodes => nodeLog => nodes.SelectList(x => x.Id).Contains(nodeLog.ApprovalFlowNodeId));
        ConfigLazyQuery(x => x.RejectionLogs,
            log => log.ApprovalFlowNodeId == Id && log.LogType == ApprovalFlowNodeLogType.Reject,
            nodes => log => nodes.SelectList(x => x.Id).Contains(log.ApprovalFlowNodeId) && log.LogType == ApprovalFlowNodeLogType.Reject);
        ConfigLazyQuery(x => x.AuditUser, user => user.Id == AuditUserId, nodes => user => nodes.SelectList(x => x.AuditUserId).Contains(user.Id));
        ConfigLazyQuery(x => x.ConsultUser, user => user.Id == ConsultUserId, nodes => user => nodes.SelectList(x => x.ConsultUserId).Contains(user.Id));
        ConfigLazyQuery(x => x.ApprovalFlow, user => user.Id == ApprovalFlowId, nodes => approvalFlow => nodes.SelectList(x => x.ApprovalFlowId).Contains(approvalFlow.Id));
        ConfigLazyQuery(x => x.FlowNodes, node => node.ApprovalFlowId == ApprovalFlowId,
            nodes => node => nodes.SelectList(x => x.ApprovalFlowId).Contains(node.ApprovalFlowId));
    }

    public ApprovalFlowNode(ApprovalFlowNodeTemplate data, IUnitOfWork? uow = default)
        : this(data, auditUserId: null)
    {
        uow?.Attach(this);
    }

    internal ApprovalFlowNode(ApprovalFlowNodeTemplate data, string? auditUserId)
        : this()
    {
        AuditUserId = RequireApprover(string.IsNullOrWhiteSpace(auditUserId) ? data.AuditUserId : auditUserId);
        this.FormFields = data.FormFields.Select(x => x.Copy()).ToList();
        this.Description = data.Description;
        this.IsFromTemplate = true;
        this.AuditRole = data.AuditRole;
        Name = RequireName(data.Name, data.Index);
        this.Index = data.Index;
        this.CarbonCopyUserIds = data.CarbonCopyUserIds.ToList();
    }

    public ApprovalFlowNode(IApprovalFlowNodeData data, IUnitOfWork? uow = default)
        : this(data, data.Index.GetValueOrDefault())
    {
        uow?.Attach(this);
    }

    internal ApprovalFlowNode(IApprovalFlowNodeData data, int index)
        : this()
    {
        Name = RequireName(data.Name, index);
        AuditUserId = RequireApprover(data.AuditUserId);
        IsFromTemplate = data.IsFromTemplate.GetValueOrDefault();
        AuditRole = data.AuditRole;
        Description = data.Description;
        ApprovalFlowId = data.ApprovalFlowId;
        Index = index;
        CarbonCopyUserIds = data.CarbonCopyUserIds?.ToList() ?? [];
    }

    internal static string RequireName(string? name, int index)
        => string.IsNullOrWhiteSpace(name) ? throw new UserFriendlyException($"请填写第 {index + 1} 个审批节点的名称.") : name;

    internal static string RequireApprover(string? userId)
        => string.IsNullOrWhiteSpace(userId) ? throw new UserFriendlyException("请确定各节点审批人.") : userId;

    public ApprovalFlowNode(ApprovalFlowNode data, IUnitOfWork uow = default)
        : this()
    {
        this.FormFields = data.FormFields.Select(x => x.Copy()).ToList();
        this.FormValues = data.FormValues.Select(x => x.Copy()).ToList();
        this.IsFromTemplate = data.IsFromTemplate;
        this.AuditRole = data.AuditRole;
        this.Name = data.Name;
        this.Description = data.Description;
        this.AuditUserId = data.AuditUserId;
        this.ApprovalFlowId = data.ApprovalFlowId;
        this.CarbonCopyUserIds = data.CarbonCopyUserIds?.ToList() ?? [];
        uow?.Attach(this);
    }

    [HotChocolate.GraphQLIgnore]
    public string Revision { get; set => field = value ?? ""; } = "";
    public List<ApprovalFormField> FormFields { get; set; } = [];
    public List<ApprovalFormValue> FormValues { get; set; } = [];
    public List<ApprovalFlowConsultation> Consultations { get; set; } = [];

    // 旧题以节点 Id 为题号, 仅有收件人和日志, 无法还原逐人征询时的原始题面和时间.
    [BsonElement, BsonIgnoreIfNull]
    private ConsultationReceipt? LegacyReply { get; set; }

    private sealed record ConsultationReceipt(string UserId, string Message);
    [AutoBatchLoadDependsOn(nameof(ApprovalFlow))]
    public bool IsActive => IsActiveIn(ApprovalFlow.Value);
    internal bool IsCompleted => HasCompleted(NodeStatus);

    internal static bool HasCompleted(ApprovalFlowNodeStatus status) =>
        (status & (ApprovalFlowNodeStatus.Approved | ApprovalFlowNodeStatus.Rejected | ApprovalFlowNodeStatus.Transferred)) != 0;

    internal bool IsActiveIn(ApprovalFlow flow) => flow.Status == ApprovalFlowStatus.Processing
        && flow.ActiveIndex == Index
        && !IsCompleted;
    [AutoBatchLoadDependsOn(nameof(ApprovalFlow))]
    public bool CanOperate => IsActive && !string.IsNullOrWhiteSpace(AuditUserId)
        && AuditUserId == CurrentUser.UserId;
    [AutoBatchLoadDependsOn(nameof(ApprovalFlow))]
    public string? PendingConsultationId => PendingConsultationIn(ApprovalFlow.Value);

    private string? PendingConsultationIn(ApprovalFlow flow)
    {
        if (!IsActiveIn(flow) || !NodeStatus.HasFlag(ApprovalFlowNodeStatus.Consulting)) return null;
        var userId = CurrentUser.UserId;
        if (string.IsNullOrEmpty(userId)) return null;
        // Nodes persisted before per-recipient history have exactly one original question.
        if (Consultations.Count == 0) return ConsultUserId == userId ? Id : null;
        return Consultations.SingleOrDefault(x => x.UserId == userId && x.RepliedAt == null)?.Id;
    }
    [AutoBatchLoadDependsOn(nameof(ApprovalFlow))]
    public bool CanEditForm => ApprovalFlow.Value.Status == ApprovalFlowStatus.Processing
        && !string.IsNullOrWhiteSpace(AuditUserId) && AuditUserId == CurrentUser.UserId
        && !IsCompleted;

    public Lazy<ApprovalFlow> ApprovalFlow => LazyQuery(() => ApprovalFlow);

    public Lazy<IUser> AuditUser => LazyQuery(() => AuditUser);

    public IQueryable<ApprovalFlowNodeLog> ChatLogs => LazyQuery(() => ChatLogs);
    internal IQueryable<ApprovalFlowNodeLog> RejectionLogs => LazyQuery(() => RejectionLogs);

    // A repeated earlier step keeps its approval in history. Its rejection log identifies the superseded decision.
    [AutoBatchLoadDependsOn(nameof(RejectionLogs))]
    public bool IsEffective => (NodeStatus & (ApprovalFlowNodeStatus.Transferred | ApprovalFlowNodeStatus.Rejected)) == 0
        && (!NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved) || RejectionLogs.ToList().Count == 0);

    public Lazy<IUser> ConsultUser => LazyQuery(() => ConsultUser);

    private ICurrentUser CurrentUser => this.ServiceProvider.GetService<ICurrentUser>();

    private IQueryable<ApprovalFlowNode> FlowNodes => LazyQuery(() => FlowNodes);

    [AutoBatchLoadDependsOn(nameof(FlowNodes))]
    public ApprovalFlowNode? NextNode => FlowNodes.FirstOrDefault(x => x.Index == Index + 1);

    [AutoBatchLoadDependsOn(nameof(FlowNodes))]
    public ApprovalFlowNode? PreviousNode => FlowNodes.FirstOrDefault(x => x.Index == Index - 1);

    public string? ApprovalComment { get; set; }
    public string ApprovalFlowId { get; set; }
    public DateTime? ApprovalTime { get; set; }
    public string? AuditRole { get; set; }
    public string? AuditUserId { get; set; }
    public List<string> CarbonCopyUserIds { get; set => field = value ?? []; } = [];
    public string? ConsultUserId { get; set; }
    public string? Description { get; set; }
    public int Index { get; set; }
    public bool IsFromTemplate { get; set; }
    // 存量实例可能没有名称. 读取时按当前顺序展示, 不依赖模板或 BSON 字段的加载顺序.
    public string Name
    {
        get => string.IsNullOrWhiteSpace(field) ? $"审批节点 {Index + 1}" : field;
        private set;
    } = "";
    public ApprovalFlowNodeStatus NodeStatus { get; set; }

    public async Task Approve(ApproveApprovalFlowNodeRequest request)
    {
        if (request.NodeId != Id) throw new UserFriendlyException("审批请求与当前节点不一致.");
        var flow = ApprovalFlow.Value;
        flow.RequireRevision(request.Revision);
        CheckActive();
        CheckIntegrity();
        CheckAuditUser();
        CheckNotConsulting();
        var next = NextNode;
        if (next == null) flow.CheckAssociation();
        ApplyForm(request.Values.HasValue ? request.Values.Value : FormValues, requireComplete: true);
        RecordDecision(ApprovalFlowNodeStatus.Approved, request.Message);
        Uow.Create(this.Id, ApprovalFlowNodeLogType.Approve, CurrentUser.UserId, "", request.Message);
        if (next == null)
        {
            await flow.Finish();
        }
        else
        {
            await next.Start();
        }

        flow.ActiveIndex += 1;
        this.AddDomainEvent(new ApprovalFlowNodeApprovedEvent(this));
    }

    private void RecordDecision(ApprovalFlowNodeStatus decision, string? comment)
    {
        NodeStatus |= decision;
        ApprovalComment = comment;
        ApprovalTime = DateTime.Now;
    }

    public async Task BulkReject(string message, string targetNodeId, string revision)
    {
        var flow = ApprovalFlow.Value;
        flow.RequireRevision(revision);
        CheckActive();
        CheckNotConsulting();
        CheckIntegrity();
        CheckAuditUser();
        if (string.IsNullOrWhiteSpace(message)) throw new UserFriendlyException("请填写驳回意见.");
        var path = flow.ReviewPath();
        var first = path.FindIndex(node => node.Id == targetNodeId);
        if (first < 0) throw new UserFriendlyException("请从当前有效路径选择驳回目标.");
        var retry = path.GetRange(first, path.Count - first);
        RecordDecision(ApprovalFlowNodeStatus.Rejected, message);
        var insertAfter = Index;
        foreach (var node in retry)
        {
            Uow.Create(node.Id, ApprovalFlowNodeLogType.Reject, CurrentUser.UserId, "", message);
            flow.InsertNode(insertAfter++, Uow.Create(node));
        }
        flow.ActiveIndex = Index + 1;
        await flow.ActiveNode!.Start();
        this.AddDomainEvent(new ApprovalFlowNodeRejectedEvent(this, retry));
    }

    public async Task CarbonCopy(List<string> userIds, string revision)
    {
        var flow = ApprovalFlow.Value;
        flow.RequireRevision(revision);
        CheckActive();
        CheckIntegrity();
        CheckAuditUser();

        var recipients = userIds.Distinct().ToList();
        if (recipients.Count == 0 || recipients.Any(string.IsNullOrWhiteSpace))
            throw new UserFriendlyException("请选择抄送人.");
        if (recipients.Any(CarbonCopyUserIds.Contains))
            throw new UserFriendlyException("所选人员中已有用户被抄送, 请重新选择.");
        ApprovalFormValidation.Users(Uow, recipients, flow.OrgCode);
        MarkAsViewed();

        foreach (var recipient in recipients)
        {
            flow.EnsureStakeholder(recipient, ApprovalFlowOwnershipType.CarbonCopy);
            Uow.Create(Id, ApprovalFlowNodeLogType.CarbonCopy, AuditUserId, recipient, "");
        }
        CarbonCopyUserIds = [.. CarbonCopyUserIds, .. recipients];
        flow.MarkRevisionChanged();
        var message = await Uow.Request(new CreateMessageRequest
        {
            Severity = MessageSeverityType.Info,
            Text = $"【工作流】: 审批人 {CurrentUser.User!.Nickname} 抄送了 {flow.Name} .",
            Meta = new JsonObject([new("ApprovalFlowId", ApprovalFlowId)]),
        });
        await Uow.Request(new SendNotificationMessageRequest
        {
            MessageId = message.Id,
            Revision = message.Revision,
            ToUserIds = recipients
        });
    }
    //public ImmutableDictionary<string, string> AttachFiles { get; set; } = new Dictionary<string, string>().ToImmutableDictionary();

    public void SaveForm(string revision, List<ApprovalFormValue> values)
    {
        ApprovalFlow.Value.RequireRevision(revision);
        if (!CanEditForm) throw new UserFriendlyException("仅节点审批人可在节点办理结束前修改表单.");
        ApplyForm(values, requireComplete: false);
        MarkAsViewed();
        // 即使表单值相同, 新增的办理日志也需要校验节点和流程版本.
        this.MarkRevisionChanged();
        ApprovalFlow.Value.MarkRevisionChanged();
        Uow.Create(Id, ApprovalFlowNodeLogType.Edit, CurrentUser.UserId, "", "更新节点表单");
    }

    private void ApplyForm(List<ApprovalFormValue>? values, bool requireComplete)
    {
        if (values == null) throw new UserFriendlyException("节点表单不能为 null, 清空请传 [].");
        var validated = ApprovalFormValidation.Values(FormFields, values, requireComplete);
        ApprovalFormValidation.References(Uow, FormFields, validated);
        FormValues = validated;
    }

    private void CheckActive()
    {
        if (!IsActive)
            throw new UserFriendlyException("仅当前办理节点可执行此操作.");
    }

    private void CheckAuditUser()
    {
        if (this.AuditUserId.IsNullOrEmpty())
        {
            throw new UserFriendlyException("节点审批人尚未确定, 无法操作尚未开始的工作流节点.");
        }
        if (this.AuditUserId != CurrentUser.UserId)
        {
            throw new UserFriendlyException("您无权操作该工作流节点, 请确认后重试, 如有相关疑问请联系客服人员.");
        }
    }


    private void CheckIntegrity()
    {
        if (ApprovalFlow.Value.Nodes.Any(x => x.AuditUserId == null))
        {
            throw new UserFriendlyException("流程信息尚未补全, 请等待流程发起者完成相关配置再行操作.");
        }
    }

    private void CheckNotConsulting()
    {
        if (this.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Consulting))
        {
            throw new UserFriendlyException("节点正处于征询状态, 请等待全部征询对象回复.");
        }
    }

    public async Task Consult(string userId, string message, string revision)
        => await ConsultUsers([userId], message, revision);

    public async Task ConsultUsers(List<string> userIds, string message, string revision)
    {
        ApprovalFlow.Value.RequireRevision(revision);
        CheckActive();
        CheckNotConsulting();
        CheckIntegrity();
        CheckAuditUser();
        var recipients = userIds.Distinct().ToList();
        if (recipients.Count == 0 || recipients.Any(string.IsNullOrWhiteSpace)
            || recipients.Contains(AuditUserId) || string.IsNullOrWhiteSpace(message)
            || Uow.Query<IUser>().Count(x => recipients.Contains(x.Id)) != recipients.Count)
            throw new UserFriendlyException("请选择有效的征询对象并填写征询内容.");
        ApprovalFormValidation.Users(Uow, recipients, ApprovalFlow.Value.OrgCode);
        MarkAsViewed();
        foreach (var recipient in recipients)
        {
            this.ApprovalFlow.Value.EnsureStakeholder(recipient, ApprovalFlowOwnershipType.Consult);
            this.Consultations.Add(new ApprovalFlowConsultation
            {
                UserId = recipient, FromUserId = AuditUserId!, Message = message
            });
            Uow.Create(this.Id, ApprovalFlowNodeLogType.Consult, this.AuditUserId, recipient, message);
        }
        this.ConsultUserId = recipients[0];
        this.NodeStatus |= ApprovalFlowNodeStatus.Consulting;
        ApprovalFlow.Value.MarkRevisionChanged();
        var user = CurrentUser.User;
        var messageEntity = await this.Uow.Request(new CreateMessageRequest()
        {
            Severity = MessageSeverityType.Warn,
            Text = $"【工作流】: {this.ApprovalFlow.Value.Name} 的审批人 {user.Nickname} 向您发起了征询.",
            Meta = new JsonObject([new("ApprovalFlowId", this.ApprovalFlowId)]),
        });
        await this.Uow.Request(new SendNotificationMessageRequest()
        {
            MessageId = messageEntity.Id,
            Revision = messageEntity.Revision,
            ToUserIds = recipients
        });
    }

    //public async Task AddAttachFile(Guid fileId)
    //{
    //    var fileName = await IocManager.Instance.Resolve<IDataFileObjectManager>().GetFileNameAsync(fileId);
    //    this.AttachFiles = this.AttachFiles.Add(fileId.ToString(), fileName);
    //    this.ApprovalFlow?.ActiveNode?.ChatLogs.Add(new ApprovalFlowNodeLog(ApprovalFlowNodeLogType.AttachFile, CurrentUser.UserId, fileId, fileName));
    //}

    public void Edit(IApprovalFlowNodeData approvalFlowNodeData)
    {
        if (IsCompleted || (IsActive && approvalFlowNodeData.AuditUserId != AuditUserId))
            throw new UserFriendlyException("已办理的节点不可修改, 当前审批人变更请通过转交或流程改派办理.");
        var name = RequireName(approvalFlowNodeData.Name, Index);
        var recipients = approvalFlowNodeData.CarbonCopyUserIds ?? [];
        if (AuditRole == approvalFlowNodeData.AuditRole && AuditUserId == approvalFlowNodeData.AuditUserId
            && Description == approvalFlowNodeData.Description && Name == name
            && CarbonCopyUserIds.SequenceEqual(recipients)) return;
        this.AuditRole = approvalFlowNodeData.AuditRole;
        this.AuditUserId = approvalFlowNodeData.AuditUserId;
        this.Description = approvalFlowNodeData.Description;
        Name = name;
        this.CarbonCopyUserIds = recipients;
        ApprovalFlow.Value.MarkRevisionChanged();
    }

    public void MarkAsViewed()
    {
        if (!CanOperate || NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed)) return;
        this.NodeStatus |= ApprovalFlowNodeStatus.Viewed;
        ApprovalFlow.Value.MarkRevisionChanged();
        if (!ChatLogs.Any(log => log.LogType == ApprovalFlowNodeLogType.View))
        {
            Uow.Create(this.Id, ApprovalFlowNodeLogType.View, CurrentUser.UserId, "", "");
        }
    }

    public void Reply(string consultationId, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new UserFriendlyException("请填写征询回复.");
        // 回执允许重放, 但不保留历史组织或租户的可见范围.
        var flow = Uow.Query<ApprovalFlow>().GetById(ApprovalFlowId)
            ?? throw new UserFriendlyException("审批节点不存在或无权访问.");
        var userId = CurrentUser.UserId;
        var consultation = Consultations.SingleOrDefault(x => x.Id == consultationId && x.UserId == userId);
        if (consultation?.RepliedAt != null && consultation.Reply == message) return;
        if (consultationId == Id && LegacyReply is { } receipt && receipt.UserId == userId && receipt.Message == message)
            return;

        if (string.IsNullOrEmpty(consultationId) || PendingConsultationIn(flow) != consultationId)
            throw new WriteConflictException(WriteConflictReason.SelectionChanged, "征询已变更, 请刷新后重新核对.");

        if (consultation == null)
            LegacyReply = new ConsultationReceipt(userId!, message);
        else
        {
            consultation.Reply = message;
            consultation.RepliedAt = DateTimeOffset.UtcNow;
        }
        ConsultUserId = Consultations.FirstOrDefault(x => x.RepliedAt == null)?.UserId;
        flow.MarkRevisionChanged();
        if (ConsultUserId == null) NodeStatus &= ~ApprovalFlowNodeStatus.Consulting;
        Uow.Create(Id, ApprovalFlowNodeLogType.ConsultChat, userId, "", message);
        this.AddDomainEvent(new ApprovalFlowNodeConsultRepliedEvent(this, userId));
    }

    public Task Start()
    {
        Activate();
        return Task.CompletedTask;
    }

    private void Activate()
    {
        if (NodeStatus.HasFlag(ApprovalFlowNodeStatus.Started)) this.MarkRevisionChanged();
        this.NodeStatus |= ApprovalFlowNodeStatus.Started;
        ApprovalFlow.Value.MarkRevisionChanged();
        this.AddDomainEvent(new ApprovalFlowNodeStartEvent(this));
    }

    public Task Transfer(string userId, string revision)
    {
        ApprovalFlow.Value.RequireRevision(revision);
        CheckAuditUser();
        var previous = AuditUserId!;
        Reassign(userId);
        this.AddDomainEvent(new ApprovalFlowNodeTransferredEvent(this, previous, userId));
        return Task.CompletedTask;
    }

    internal ApprovalFlowNode Reassign(string userId)
    {
        CheckActive();
        CheckNotConsulting();
        CheckIntegrity();
        if (string.IsNullOrWhiteSpace(userId) || userId == AuditUserId)
            throw new UserFriendlyException("请选择有效的转交对象.");
        var flow = ApprovalFlow.Value;
        ApprovalFormValidation.Users(Uow, [userId], flow.OrgCode);
        NodeStatus |= ApprovalFlowNodeStatus.Transferred;
        flow.EnsureStakeholder(userId, ApprovalFlowOwnershipType.Participate);
        Uow.Create(Id, ApprovalFlowNodeLogType.Transfer, CurrentUser.UserId, userId, "");
        var replacement = Uow.Create(this);
        replacement.AuditUserId = userId;
        flow.InsertNode(Index, replacement);
        flow.ActiveIndex = replacement.Index;
        replacement.Activate();
        return replacement;
    }

    private bool HasBeenReviewed()
    {
        if (IsCompleted || (NodeStatus & (ApprovalFlowNodeStatus.Viewed | ApprovalFlowNodeStatus.Consulting)) != 0)
            return true;

        if (Consultations.Count != 0 || LegacyReply != null) return true;

        // 存量节点可能仅保留办理日志. 模板预置的抄送名单本身不能证明查阅.
        return ChatLogs.Any(log => log.LogType == ApprovalFlowNodeLogType.View
            || log.LogType == ApprovalFlowNodeLogType.CarbonCopy
            || log.LogType == ApprovalFlowNodeLogType.Consult || log.LogType == ApprovalFlowNodeLogType.ConsultChat);
    }

    public async Task Withdraw(string revision)
    {
        var flow = ApprovalFlow.Value;
        flow.RequireRevision(revision);
        CheckAuditUser();
        if (flow.Status != ApprovalFlowStatus.Processing || !NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved))
            throw new UserFriendlyException("仅办理中的已通过节点可撤回.");
        var next = NextNode;
        if (flow.ActiveIndex != Index + 1 || next == null || next.HasBeenReviewed())
        {
            throw new UserFriendlyException($"下一节点已被审批人查阅, 无法撤回.");
        }
        this.NodeStatus &= ~ApprovalFlowNodeStatus.Approved;
        this.ApprovalTime = null;
        this.ApprovalComment = "已撤回";
        Uow.Create(this.Id, ApprovalFlowNodeLogType.Withdraw, CurrentUser.UserId, "", "");
        flow.ActiveIndex -= 1;
        var messageEntity = await this.Uow.Request(new CreateMessageRequest()
        {
            Severity = MessageSeverityType.Info,
            Text = $"【工作流】: 审批人 {this.AuditUser.Value.Nickname} 撤回了审批意见.",
            Meta = new JsonObject([new("ApprovalFlowId", this.ApprovalFlowId)]),
        });
        await this.Uow.Request(new SendNotificationMessageRequest()
        {
            MessageId = messageEntity.Id,
            Revision = messageEntity.Revision,
            ToUserIds = [.. this.CarbonCopyUserIds]
        });
    }
}


public class ApprovalFlowConsultation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = "";
    public string FromUserId { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? Reply { get; set; }
    public DateTimeOffset? RepliedAt { get; set; }
}

public enum ApprovalFlowOwnershipType
{
    Create = 0,
    Participate = 1,
    Consult = 2,
    CarbonCopy = 3,
    Subscribe = 4
}

[Flags]
public enum ApprovalFlowNodeStatus
{
    Created = 0,
    Started = 1,
    Viewed = 2,
    Consulting = 4,
    Approved = 8,
    Rejected = 16,
    Transferred = 32,
}
