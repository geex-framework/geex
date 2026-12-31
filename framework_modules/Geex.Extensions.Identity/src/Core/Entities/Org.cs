using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Validation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;
using Volo.Abp.Threading;

namespace Geex.Extensions.Identity.Core.Entities;

internal sealed record OrgDetailsChangedEvent(string OrgId) : MediatX.IEvent;
internal sealed record OrgCodesAssignedEvent : MediatX.IEvent;

public partial class Org : Entity<Org>, IOrg, ITenantImpactMember
{
    public const string DefaultRootCode = "root";

    public string Revision { get; set => field = value ?? ""; } = "";

    public Org()
    {
    }

    public Org(string code, string name, OrgTypeEnum orgTypeEnum = default)
    {
        Code = code;
        Name = name;
        OrgType = orgTypeEnum ?? OrgTypeEnum.Default;
    }

    private IQueryable<Org> _allSubOrgsQuery => DbContext.Query<Org>().InTenant(TenantCode).Where(x => x.Code.StartsWith(Code + "."));

    private IEnumerable<IOrg> _directSubOrgsQuery => _allSubOrgsQuery.AsEnumerable().Where(x => x.Code.Count(y => y == '.') == this.Code.Count(y => y == '.') + 1);

    /// <summary>
    ///     所有父组织编码
    /// </summary>
    public List<string> AllParentOrgCodes => AncestorCodes(Code);

    private static List<string> AncestorCodes(string code)
    {
        var path = new List<string>();
        for (var i = code.IndexOf('.'); i >= 0; i = code.IndexOf('.', i + 1))
            path.Add(code[..i]);
        return path;
    }

    /// <summary>
    ///     所有父组织
    /// </summary>
    public IQueryable<IOrg> AllParentOrgs => DbContext.Query<Org>().InTenant(TenantCode).Where(x => AllParentOrgCodes.Contains(x.Code));

    /// <summary>
    ///     所有子组织编码
    /// </summary>
    public List<string> AllSubOrgCodes => _allSubOrgsQuery.Select(x => x.Code).ToList();

    /// <summary>
    ///     所有子组织
    /// </summary>
    public IQueryable<IOrg> AllSubOrgs => _allSubOrgsQuery;

    /// <summary>
    ///     直系子组织编码
    /// </summary>
    public List<string> DirectSubOrgCodes => _directSubOrgsQuery.Select(x => x.Code).ToList();

    /// <summary>
    ///     直系子组织
    /// </summary>
    public IEnumerable<IOrg> DirectSubOrgs => _directSubOrgsQuery;

    /// <summary>
    ///     父组织
    /// </summary>
    public IOrg ParentOrg => DbContext.Query<Org>().InTenant(TenantCode).FirstOrDefault(x => ParentOrgCode == x.Code);

    /// <summary>
    ///     父组织编码
    /// </summary>
    public string ParentOrgCode => Code.Split('.').SkipLast(1).JoinAsString(".");

    /// <summary>
    ///     编码
    /// </summary>
    public string Code { get; private set; }

    // 仅新建和改码时纳入唯一索引, 旧组织的重复编码由操作前的歧义检查处理.
    [BsonElement, BsonIgnoreIfNull]
    private string? CodeScope { get; set; }

    internal static void ScheduleCodeCheck(IUnitOfWork work)
    {
        // 保存拦截只执行一次, 后续事件仍可引入新的改码或复用. 同一轮合并检查整棵子树.
        var pending = work.DbContext.DomainEvents;
        var check = new OrgCodesAssignedEvent();
        if (work.DbContext.RequireDomainEventSuccess && !pending.Contains(check)) pending.Enqueue(check);
    }

    internal static async Task ReleaseReusedCodes(DbContext db, CancellationToken cancellation)
    {
        var tracked = db.MemoryDataCache[typeof(Org)];
        var claimed = tracked.Values.OfType<Org>().Select(x => (x.TenantCode ?? "", x.Code)).ToHashSet();
        var reused = db.DbDataCache[typeof(Org)].Values.OfType<Org>()
            .Where(old => old.CodeScope != null && claimed.Contains((old.CodeScope, old.Code)) &&
                tracked.GetValueOrDefault(old.Id) is Org current && current.Code != old.Code);

        // 最终写入按 ID 排序. 在同一事务中先释放被复用的旧键, 包括通过中间编码互换的情形.
        foreach (var original in reused.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var filter = Builders<Org>.Filter;
            var holder = filter.Eq(x => x.Id, original.Id) & filter.Eq(x => x.CodeScope, original.CodeScope)
                & filter.Eq(x => x.Code, original.Code) & RevisionFilter.For<Org>(original.Revision);
            try
            {
                var result = await db.Collection<Org>().UpdateOneAsync(db.Session, holder,
                    Builders<Org>.Update.Unset(x => x.CodeScope), cancellationToken: cancellation);
                if (result.MatchedCount != 1)
                    throw new RevisionConflictException(typeof(Org), original.Id, original.Revision);
            }
            catch (MongoException error) when (error is MongoCommandException { Code: 112 }
                or MongoWriteException { WriteError.Code: 112 })
            {
                throw new RevisionConflictException(typeof(Org), original.Id, original.Revision, error);
            }
            // 仅同步索引字段的事务内快照, 让最终条件写入一并恢复 CodeScope. 原版本和业务字段保持不变.
            original.CodeScope = null;
        }
    }

    public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
    {
        if (CodeScope != null || ModifiedOn == default && (DbContext == null || !DbContext.DbDataCache[typeof(Org)].ContainsKey(Id)))
            CodeScope = TenantCode ?? string.Empty;
        return base.Validate(cancellation);
    }

    public string Name { get; set; }

    /// <summary>
    ///     组织类型
    /// </summary>
    public OrgTypeEnum OrgType { get; set; }

    /// <summary>
    ///     是否已归档。业务侧约定的"封存"标记（如学校场景毕业届的组织节点）；框架默认查询行为不变，
    ///     是否排除归档节点由调用方显式过滤（orgs 查询已支持按本字段筛选）。归档不影响历史数据可见性。
    /// </summary>
    public bool IsArchived { get; set; }

    /// <inheritdoc />
    public string? TenantCode { get; set; }

    internal static Org Create(IUnitOfWork work, string? tenantCode, string code, string name, OrgTypeEnum? type)
    {
        ValidateCode(code);
        if (string.IsNullOrWhiteSpace(name))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "组织名称不能为空.");

        var organizations = work.Query<Org>().InTenant(tenantCode);
        if (organizations.Any(x => x.Code == code))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"组织编码 {code} 已存在.");
        var parent = code.LastIndexOf('.');
        if (parent >= 0) NearestAncestor(organizations, code)?.MarkRevisionChanged();
        var org = work.Attach(new Org(code, name, type ?? OrgTypeEnum.Default) { TenantCode = tenantCode });
        if (parent >= 0)
        {
            var parentCode = org.ParentOrgCode;
            var members = work.Query<User>().InTenant(tenantCode).Where(x => x.OrgCodes.Contains(parentCode)).ToList();
            foreach (var member in members) member.AddOrg(org);
        }
        return org;
    }

    private static void ValidateCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Split('.').Any(string.IsNullOrWhiteSpace))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "组织编码和各级编码不能为空.");
    }

    // 子树按编码前缀删除/改码, 中间层缺失时也要和最近的现存祖先竞争版本.
    private static Org? NearestAncestor(IQueryable<Org> organizations, string code)
    {
        var path = AncestorCodes(code);
        var ancestors = organizations.Where(x => path.Contains(x.Code)).ToList().ToLookup(x => x.Code);
        for (var i = path.Count - 1; i >= 0; --i)
        {
            if (!ancestors.Contains(path[i])) continue;
            return UniqueParent(ancestors[path[i]].ToList(), path[i], true);
        }
        return null;
    }

    internal static Org? RequireUnambiguousParent(IQueryable<Org> organizations, string code, bool required)
        => UniqueParent(organizations.Where(x => x.Code == code).Take(2).ToList(), code, required);

    private static Org? UniqueParent(List<Org> matches, string code, bool required)
    {
        if (matches.Count > 1 || required && matches.Count == 0)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"父组织 {code} 不存在或编码重复.");
        return matches.SingleOrDefault();
    }

    internal static List<Org> LoadTrees(IUnitOfWork work, IReadOnlyCollection<Org> roots)
    {
        var trees = new List<Org>();
        foreach (var group in roots.GroupBy(org => org.TenantCode ?? string.Empty))
        {
            var selected = group.Select(org => org.Code).ToHashSet(StringComparer.Ordinal);
            // 父子同时选中时只展开最高层. 按编码前缀包含缺少中间层的历史后代.
            var top = group.Where(org => !org.AllParentOrgCodes.Any(selected.Contains)).Select(org => org.Code);
            var tenantTrees = new List<Org>();
            // 限制 MongoDB 查询的 OrElse 表达式深度, 同时避免逐个根节点查询.
            foreach (var codes in top.Chunk(100))
            {
                var match = global::MongoDB.Entities.Utilities.PredicateBuilder.New<Org>(org => codes.Contains(org.Code));
                foreach (var code in codes)
                {
                    var prefix = code + ".";
                    match.Or(org => org.Code.StartsWith(prefix));
                }
                tenantTrees.AddRange(Queryable.Where(work.Query<Org>().InTenant(group.Key), match));
            }
            var found = tenantTrees.Select(org => org.Id).ToHashSet();
            if (group.Any(org => !found.Contains(org.Id)) || tenantTrees.DistinctBy(org => org.Code).Count() != tenantTrees.Count)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "组织不存在或子树中有重复编码, 请先核对组织.");
            trees.AddRange(tenantTrees);
        }
        return trees;
    }

    private IQueryable<User> MembersOf(string[] codes) =>
        Uow.Query<User>().InTenant(TenantCode).Where(user => user.OrgCodes.Any(code => codes.Contains(code)));

    /// <inheritdoc />
    public void SetCode(string newOrgCode)
    {
        this.RequireTracked();
        ChangeCode(newOrgCode, null);
    }

    private void ChangeCode(string newOrgCode, OrganizationReference? selectedParent)
    {
        ValidateCode(newOrgCode);
        var original = Code;
        var organizations = Uow.Query<Org>().InTenant(TenantCode);
        var parent = newOrgCode.LastIndexOf('.');
        Org? targetParent = null;
        if (parent >= 0 && selectedParent != null)
            targetParent = RequireUnambiguousParent(organizations, newOrgCode[..parent], required: false);
        else if (parent >= 0 && original != newOrgCode)
            targetParent = NearestAncestor(organizations, newOrgCode);
        if (selectedParent != null && targetParent?.Id != selectedParent.Id)
            throw new WriteConflictException(WriteConflictReason.SelectionChanged, "父组织已变化, 请重新选择.", "newParent");
        if (original == newOrgCode) return;
        if (newOrgCode.StartsWith(original + ".", StringComparison.Ordinal))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "不能将组织移入自身或下级组织.");

        var tree = LoadTrees(Uow, [this]);
        var destinations = tree.ToDictionary(x => x.Code, x => newOrgCode + x.Code[original.Length..], StringComparer.Ordinal);
        var codes = destinations.Values.ToArray();
        var occupied = organizations.Where(x => codes.Contains(x.Code)).ToList();
        if (occupied.ExceptBy(tree.Select(x => x.Id), x => x.Id).Any())
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "目标组织或子组织编码已存在.");

        if (!DbContext.TryEnsureTransaction())
            throw new InvalidOperationException("组织改码需要数据库事务支持.");
        using var tenant = ServiceProvider.GetService<ICurrentTenant>()?.Change(TenantCode ?? string.Empty);
        Uow.DbContext.RequireDomainEventSuccess = true;
        try
        {
            targetParent?.MarkRevisionChanged();
            ApplyCodeChanges(tree, destinations);
        }
        catch
        {
            // 引用的 setter 可能在部分实体已更新后失败. 禁止调用方捕获异常后继续提交.
            try { AsyncHelper.RunSync(() => DbContext.AbortTransactionAsync(CancellationToken.None)); }
            catch (Exception error)
            {
                ServiceProvider.GetService<ILogger<Org>>()?.LogError(error, "Failed to abort organization code change.");
            }
            throw;
        }
    }

    private void ApplyCodeChanges(List<Org> tree, IReadOnlyDictionary<string, string> destinations)
    {
        var oldCodes = destinations.Keys.ToArray();
        var members = MembersOf(oldCodes).ToList();
        // 在旧编码可被复用前一次确定整棵子树的引用. 同一跟踪实例可能通过基类和派生类同时命中.
        List<IOrgFilteredEntity> records;
        using (DbContext.DisableDataFilters(typeof(IOrgFilteredEntity)))
        {
            records = ServiceProvider.GetServices<IOrgReference>()
                .SelectMany(reference => reference.LoadForRecode(TenantCode, oldCodes))
                .Distinct<IOrgFilteredEntity>(ReferenceEqualityComparer.Instance).ToList();
        }

        var moved = tree.ToDictionary(org => org.Code);
        foreach (var org in tree.OrderBy(x => x.Code.Length))
        {
            var oldCode = org.Code;
            org.Code = destinations[oldCode];
            org.CodeScope = org.TenantCode ?? string.Empty;
            org.AddDomainEvent(new OrgCodeChangedEvent(oldCode, org.Code) { TenantCode = TenantCode });
        }
        ScheduleCodeCheck(Uow);
        foreach (var member in members) member.ReplaceOrgCodes(moved);
        foreach (var record in records)
        {
            var target = destinations[record.OrgCode!];
            record.OrgCode = target;
            if (record.OrgCode != target)
                throw new BusinessException(GeexExceptionType.ValidationFailed,
                    message: $"{record.GetType().Name} 未能更新组织编码.");
        }
    }

    public override Task<long> DeleteAsync(CancellationToken cancellation = default)
        => DeleteTreesAsync(LoadTrees(Uow, [this]), cancellation);

    internal static async Task<long> DeleteTreesAsync(List<Org> trees, CancellationToken cancellation)
    {
        foreach (var group in trees.GroupBy(org => org.TenantCode ?? string.Empty))
            group.First().RequireDeletable(group.Select(org => org.Code).ToArray(), cancellation);

        foreach (var code in trees.Select(org => org.TenantCode).Distinct())
            trees[0].Uow.MarkTenantImpactChanged(code);

        long result = 0;
        foreach (var org in trees.OrderByDescending(x => x.Code.Length))
            result += await org.DeleteNodeAsync(cancellation);
        return result;
    }

    private void RequireDeletable(string[] currentCodes, CancellationToken cancellation)
    {
        if (MembersOf(currentCodes).Any())
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "组织或下级组织中存在用户, 请先移除用户.");

        // 删除完整子树前也要检查操作者不可见的业务引用. 租户范围由每个引用的归属契约限定.
        using (ServiceProvider.GetService<ICurrentTenant>()?.Change(TenantCode ?? string.Empty))
        using (Uow.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity)))
        {
            foreach (var reference in ServiceProvider.GetServices<IOrgReference>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (reference.ReferencesAny(TenantCode, currentCodes))
                    throw new BusinessException(GeexExceptionType.ValidationFailed,
                        message: "组织或下级组织仍有业务记录引用, 无法删除.");
            }
        }
    }

    private Task<long> DeleteNodeAsync(CancellationToken cancellation) => base.DeleteAsync(cancellation);

    /// <summary>
    ///     更新组织信息
    /// </summary>
    public void UpdateOrg(UpdateOrgRequest request)
    {
        this.RequireTracked();
        this.RequireRevision(request.Id, request.Revision);
        if (request.Name.HasValue && string.IsNullOrWhiteSpace(request.Name.Value) ||
            request.Code.HasValue && string.IsNullOrWhiteSpace(request.Code.Value) ||
            request.OrgType is { HasValue: true, Value: null })
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "组织名称/编码/类型不能为空.");

        var codeChanged = request.Code.HasValue && request.Code.Value != Code;
        if (codeChanged) ChangeCode(request.Code.Value!, null);
        else if (request.Name.HasValue && request.Name.Value != Name ||
                 request.OrgType.HasValue && request.OrgType.Value != OrgType)
            AddDomainEvent(new OrgDetailsChangedEvent(Id));
        if (request.Name.HasValue) Name = request.Name.Value!;
        if (request.OrgType.HasValue) OrgType = request.OrgType.Value!;
    }

    /// <inheritdoc />
    public void MoveToParent(MoveOrgRequest request)
    {
        this.RequireTracked();
        this.RequireRevision(request.Id, request.Revision);
        if (!request.NewParent.HasValue)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择父组织或明确移到根级.");
        var parent = request.NewParent.Value;
        if (parent != null && (string.IsNullOrWhiteSpace(parent.Id) || string.IsNullOrWhiteSpace(parent.Code)))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效的父组织.");
        var leaf = Code[(Code.LastIndexOf('.') + 1)..];
        ChangeCode(parent == null ? leaf : $"{parent.Code}.{leaf}", parent);
    }

    public override string ToString()
    {
        return $"{Name}[{Code}]";
    }
}
