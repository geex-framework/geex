using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Identity.Core.Entities;
using MediatX;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;

namespace Geex.Extensions.Identity.Core.Handlers
{
    public sealed class RoleHandler(IUnitOfWork work) : IRequestHandler<CopyRoleRequest, IRole>
    {
        public async Task<IRole> Handle(CopyRoleRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (work.DbContext.SupportTransaction && !work.DbContext.Session.IsInTransaction)
                work.DbContext.Session.StartTransaction();
            var (fromRole, target) = await RoleCopy.ResolveAsync(work, request.Source, request.ToRoleCode);
            // 授权版本已包含目标 ID/角色版本/直接授权和租户权限上限.
            var revision = target == null ? null : work.GetEnforcer().ReadRoleGrants(target.Id).Revision;
            if (request.TargetPermissionRevision != revision)
                throw new WriteConflictException(WriteConflictReason.RevisionChanged, "目标角色或授权已变化, 请重新预览.");

            if (target == null)
            {
                await work.RequirePermission(IdentityPermission.RolePermission.Create);
                var name = request.ToRoleName ?? $"{fromRole.Name}_Copy";
                target = work.Attach(new Role(request.ToRoleCode, name)
                {
                    Description = fromRole.Description,
                    IsEnabled = fromRole.IsEnabled
                });
            }
            target.CopyPermissionsFrom(fromRole);
            return target;
        }
    }
}
