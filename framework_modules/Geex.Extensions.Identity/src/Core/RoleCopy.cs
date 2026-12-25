using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Identity.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core;

internal sealed record RoleCopy(Role Source, Role? Target)
{
    internal static async Task<RoleCopy> ResolveAsync(IUnitOfWork work, RevisionTarget source, string toRoleCode)
    {
        await work.RequirePermission(IdentityPermission.RolePermission.Copy);
        await work.RequirePermission(AuthorizationPermission.Authorize);
        Role.EnsureCode(toRoleCode);
        var roles = work.Query<Role>().InTenant(work.ServiceProvider.GetService<ICurrentTenant>()?.Code);
        var preloaded = work.DbContext.DbDataCache.Get<Role>(source.Id) != null;
        var from = roles.SingleOrDefault(role => role.Id == source.Id)
            ?? throw new WriteConflictException(WriteConflictReason.SelectionChanged, "源角色已变化, 请重新选择.");
        from.RequireRevision(source.Revision);
        // 复制只写目标. 已跟踪的源不会参加提交时的版本检查, 仍需核对事务内的数据库版本.
        if (preloaded && roles.AsNoTracking().SingleOrDefault(role => role.Id == source.Id)?.Revision != source.Revision)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "源角色已变化, 请重新核对.");
        if (from.Code == toRoleCode)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "目标编码不能与源角色相同.");
        return new(from, roles.SingleOrDefault(role => role.Code == toRoleCode));
    }
}
