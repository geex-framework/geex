using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Gql;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class RoleMutation : MutationExtension<RoleMutation>
    {
        public Task<bool> DeleteRole(RevisionTarget[] targets) => _uow.DeleteReviewedAsync<Role>(targets);

        protected override void Configure(IObjectTypeDescriptor<RoleMutation> descriptor)
        {
            base.Configure(descriptor);
            descriptor.Field(x => x.UpdateRole(default!)).Authorize(IdentityPermission.RolePermission.Edit);
        }

        private readonly IUnitOfWork _uow;

        public RoleMutation(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        public async Task<IRole> CreateRole(CreateRoleRequest request)
        {
            if (request.IsDefault == true) await _uow.RequirePermission(IdentityPermission.RolePermission.SetDefault);
            if (request.AllowedPermissions.HasValue) await _uow.RequirePermission(AuthorizationPermission.Authorize);
            return _uow.Create(request);
        }

        public async Task<IRole> UpdateRole(UpdateRoleRequest request)
        {
            if (request.IsDefault.HasValue) await _uow.RequirePermission(IdentityPermission.RolePermission.SetDefault);
            if (request.AllowedPermissions.HasValue) await _uow.RequirePermission(AuthorizationPermission.Authorize);
            var role = await RequireRole(request.Id);
            role.UpdateRole(request);
            return role;
        }

        private async Task<Role> RequireRole(string id) =>
            await _uow.Query<Role>().OneAsync(id)
            ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色不存在或不可访问.");

        public Task<IRole> CopyRole(CopyRoleRequest request) => _uow.Request(request);

        public async Task<bool> SetRoleDefault(SetRoleDefaultRequest request)
        {
            var role = await RequireRole(request.RoleId);
            role.RequireRevision(request.Revision);
            role.SetReviewedDefault(true, request.DefaultRoleRevision);
            return true;
        }
    }
}
