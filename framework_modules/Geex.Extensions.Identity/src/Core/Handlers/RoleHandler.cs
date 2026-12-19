using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Identity.Core.Entities;
using MediatX;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core.Handlers
{
    public sealed class RoleHandler(IUnitOfWork work) : IRequestHandler<CopyRoleRequest, IRole>
    {
        public async Task<IRole> Handle(CopyRoleRequest request, CancellationToken cancellationToken)
        {
            await work.RequirePermission(IdentityPermission.RolePermission.Copy);
            await work.RequirePermission(AuthorizationPermission.Authorize);
            var roles = work.Query<Role>().InTenant(work.ServiceProvider.GetService<ICurrentTenant>()?.Code);
            var fromRole = roles.FirstOrDefault(x => x.Code == request.FromRoleCode);
            if (fromRole == null)
                throw new BusinessException($"源角色 {request.FromRoleCode} 不存在");

            var target = request.ToRoleCode.IsNullOrEmpty()
                ? null
                : roles.FirstOrDefault(x => x.Code == request.ToRoleCode);
            if (target == null)
            {
                await work.RequirePermission(IdentityPermission.RolePermission.Create);
                var code = request.ToRoleCode ?? $"{request.FromRoleCode}_Copy";
                var name = request.ToRoleName ?? $"{fromRole.Name}_Copy";
                target = work.Attach(new Role(code, name)
                {
                    Description = fromRole.Description,
                    IsEnabled = fromRole.IsEnabled
                });
            }
            cancellationToken.ThrowIfCancellationRequested();
            target.CopyPermissionsFrom(fromRole);
            return target;
        }
    }
}
