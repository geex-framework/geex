using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Gql;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class RoleMutation : MutationExtension<RoleMutation>, IHasDeleteMutation<Role>
    {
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
            return await _uow.Request(request);
        }
        
        public async Task<IRole> UpdateRole(UpdateRoleRequest request)
        {
            if (request.IsDefault.HasValue) await _uow.RequirePermission(IdentityPermission.RolePermission.SetDefault);
            return await _uow.Request(request);
        }
        
        public async Task<IRole> CopyRole(CopyRoleRequest request) => await _uow.Request(request);

        public async Task<bool> SetRoleDefault(
           SetRoleDefaultRequest request)
        {
            await _uow.Request(request);
            return true;
        }
    }
}
