using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Gql;
using Geex.Gql.Types;

using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class OrgMutation : MutationExtension<OrgMutation>
    {
        protected override void Configure(IObjectTypeDescriptor<OrgMutation> descriptor)
        {
            base.Configure(descriptor);
            descriptor.Field(x => x.UpdateOrg(default!)).Authorize(IdentityPermission.OrgPermission.Edit);
            descriptor.Field(x => x.MoveOrg(default!)).Authorize(IdentityPermission.OrgPermission.Edit);
        }

        private readonly IUnitOfWork _uow;

        public OrgMutation(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        public async Task<IOrg> CreateOrg(CreateOrgRequest request)
        {
            if (!string.IsNullOrEmpty(request.CreateUserId))
                await _uow.RequirePermission(IdentityPermission.UserPermission.AssignOrgs);
            return await _uow.Request(request);
        }

        public async Task<IOrg> UpdateOrg(UpdateOrgRequest request)
        {
            var org = await _uow.Query<Org>().OneAsync(request.Id);
            if (org == null) throw new BusinessException(GeexExceptionType.NotFound);
            org.UpdateOrg(request);
            return org;
        }

        public async Task<bool> MoveOrg(MoveOrgRequest request) => await _uow.Request(request);

        public async Task<bool> DeleteOrg(RevisionTarget[] targets, string[] expectedIds)
            => await _uow.Request(new DeleteOrgRequest(targets, expectedIds));

        public async Task<IEnumerable<IOrg>> ImportOrg(ImportOrgRequest request) => await _uow.Request(request);

        public async Task<bool> FixUserOrg() => await _uow.Request(new FixUserOrgRequest());
    }
}
