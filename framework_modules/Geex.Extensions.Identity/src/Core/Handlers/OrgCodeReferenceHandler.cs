using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Geex.MultiTenant;
using MediatX;

namespace Geex.Extensions.Identity.Core.Handlers;

internal sealed class OrgCodeReferenceHandler<T>(IUnitOfWork work) : IEventHandler<OrgCodeChangedEvent>, IOrgReference
    where T : class, IOrgFilteredEntity, ITenantFilteredEntity
{
    public bool ReferencesAny(string? tenantCode, string[] orgCodes) =>
        work.Query<T>().InTenant(tenantCode).Any(x => orgCodes.Contains(x.OrgCode!));

    public Task Handle(OrgCodeChangedEvent change, CancellationToken cancellationToken)
    {
        using var tenant = work.ServiceProvider.GetService<ICurrentTenant>()?.Change(change.TenantCode ?? string.Empty);
        using var scope = work.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        var records = work.Query<T>().InTenant(change.TenantCode)
            .Where(x => x.OrgCode == change.OldOrgCode).ToList();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            record.OrgCode = change.NewOrgCode;
            if (record.OrgCode != change.NewOrgCode)
                throw new BusinessException(GeexExceptionType.ValidationFailed,
                    message: $"{typeof(T).Name} 未能更新组织编码.");
        }
        return Task.CompletedTask;
    }
}

internal sealed class UnscopedOrgReferenceHandler<T>(IUnitOfWork work) : IEventHandler<OrgCodeChangedEvent>, IOrgReference
    where T : class, IOrgFilteredEntity
{
    public bool ReferencesAny(string? tenantCode, string[] orgCodes) =>
        work.Query<T>().Any(x => orgCodes.Contains(x.OrgCode!));

    public Task Handle(OrgCodeChangedEvent change, CancellationToken cancellationToken)
    {
        using var scope = work.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity));
        if (work.Query<T>().Any(x => x.OrgCode == change.OldOrgCode))
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: $"无法确定 {typeof(T).Name} 的组织引用所属租户, 请先实现 {nameof(ITenantFilteredEntity)}.");
        return Task.CompletedTask;
    }
}
