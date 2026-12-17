using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Identity.Core.Entities;
using MediatX;
using Geex.Extensions.Identity.Requests;
using Geex.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core.Handlers
{
    public class RoleHandler :
        IRequestHandler<QueryRequest<Role>, IQueryable<IRole>>,
        IRequestHandler<CreateRoleRequest, IRole>,
        IRequestHandler<UpdateRoleRequest, IRole>,
        IRequestHandler<CopyRoleRequest, IRole>,
        IRequestHandler<SetRoleDefaultRequest>,
        ICommonHandler<IRole, Role>
    {
        public IUnitOfWork Uow { get; }

        public RoleHandler(IUnitOfWork uow)
        {
            Uow = uow;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IQueryable<IRole>> Handle(QueryRequest<Role> request, CancellationToken cancellationToken)
        {
            return Uow.Query<Role>().WhereIf(request.Filter != default, request.Filter);
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IRole> Handle(CreateRoleRequest request, CancellationToken cancellationToken)
        {
            var role = new Role(request.RoleCode, request.RoleName, request.IsStatic ?? false, request.IsDefault ?? false);
            Uow.Attach(role);
            return role;
        }

        /// <inheritdoc />
        public virtual async Task Handle(SetRoleDefaultRequest request, CancellationToken cancellationToken)
        {
            var role = await Uow.Query<IRole>().OneAsync(request.RoleId, cancellationToken)
                ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色不存在或不可访问.");
            var defaults = Uow.Query<IRole>().InTenant(role.TenantCode).Where(x => x.IsDefault && x.Id != role.Id);
            foreach (var previous in defaults)
                previous.IsDefault = false;
            role.IsDefault = true;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IRole> Handle(UpdateRoleRequest request, CancellationToken cancellationToken)
        {
            var role = await Uow.Query<Role>().OneAsync(request.Id, cancellationToken: cancellationToken);
            role.UpdateRole(request);
            return role;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IRole> Handle(CopyRoleRequest request, CancellationToken cancellationToken)
        {
            var roles = Uow.Query<Role>().InTenant(Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code);
            var fromRole = roles.FirstOrDefault(x => x.Code == request.FromRoleCode);
            if (fromRole == null)
                throw new BusinessException($"源角色 {request.FromRoleCode} 不存在");

            var target = request.ToRoleCode.IsNullOrEmpty()
                ? null
                : roles.FirstOrDefault(x => x.Code == request.ToRoleCode);
            if (target == null)
            {
                var code = request.ToRoleCode ?? $"{request.FromRoleCode}_Copy";
                var name = request.ToRoleName ?? $"{fromRole.Name}_Copy";
                target = Uow.Attach(new Role(code, name, fromRole.IsStatic, false)
                {
                    Description = fromRole.Description,
                    IsEnabled = fromRole.IsEnabled
                });
            }
            await target.CopyPermissionsFromAsync(fromRole, cancellationToken);
            return target;
        }
    }
}
