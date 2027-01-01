using System.Linq;
using System.Threading.Tasks;

using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.Accounting;
using Geex.Gql;
using Geex.Gql.Types;

using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class UserMutation : MutationExtension<UserMutation>
    {
        public async Task<bool> DeleteUser(string[]? ids = null, RevisionTarget[]? targets = null)
        {
            if (_legacyIdentityBehavior?.Enabled == true)
                await _uow.RequirePermission(ids == null ? IdentityPermission.UserPermission.Delete : IdentityPermission.UserPermission.Edit);
            if (ids == null) return await _uow.DeleteReviewedAsync<User>(targets ?? []);
            var users = _uow.LoadReviewed<User>(ids.Select(id => new RevisionTarget(id, null)).ToArray());
            return await _uow.DeleteReviewedAsync<User>(users.Select(user => new RevisionTarget(user.Id, user.Revision)).ToArray());
        }

        protected override void Configure(IObjectTypeDescriptor<UserMutation> descriptor)
        {
            base.Configure(descriptor);
            descriptor.Field(x => x.Register(default!)).AllowAnonymous();
            if (_legacyIdentityBehavior?.Enabled == true)
            {
                var delete = descriptor.Field(x => x.DeleteUser(default!));
                delete.Authorize();
                delete.Extend().Definition.ContextData["Geex.Identity.DynamicDeletePermission"] = true;
            }
            var organizationPermission = _legacyIdentityBehavior?.Enabled == true
                ? IdentityPermission.UserPermission.Edit : IdentityPermission.UserPermission.AssignOrgs;
            descriptor.Field(x => x.ChangeOrganizationMembers(default!)).Authorize(organizationPermission);
            descriptor.Field(x => x.TransferOrganizationMembers(default!)).Authorize(organizationPermission);
        }

        private readonly IUnitOfWork _uow;
        private readonly ICurrentUser _currentUser;
        private readonly LegacyIdentityBehaviorOptions? _legacyIdentityBehavior;
        public UserMutation(IUnitOfWork uow, ICurrentUser currentUser, LegacyIdentityBehaviorOptions? legacyIdentityBehavior = null)
        {
            this._uow = uow;
            this._currentUser = currentUser;
            this._legacyIdentityBehavior = legacyIdentityBehavior;
        }
        public async Task<bool> AssignRoles(AssignRoleRequest request) => await _uow.Request(request);
        public async Task<bool> AssignOrgs(AssignOrgRequest request) => await _uow.Request(request);
        public async Task<bool> ChangeOrganizationMembers(ChangeOrganizationMembersRequest request) => await _uow.Request(request);
        public async Task<bool> TransferOrganizationMembers(TransferOrganizationMembersRequest request) => await _uow.Request(request);
        public async Task<IUser> EditUser(EditUserRequest request)
        {
            await _uow.RequireAssignmentPermissions(request.RoleIds.HasValue, request.Organizations.HasValue || request.OrgCodes.HasValue);
            return await _uow.EditVisibleUserAsync(_currentUser, request);
        }

        public async Task<IUser> CreateUser(CreateUserRequest request)
        {
            await _uow.RequireAssignmentPermissions(request.RoleIds?.Count > 0, request.Organizations?.Count > 0);
            return _uow.Create(request);
        }

        public async Task<UserImportResult> ImportUsers(ImportUsersRequest request)
        {
            await _uow.RequireAssignmentPermissions(request.Rows);
            return await _uow.Request(request);
        }

        public async Task<IUser> ResetUserPassword(ResetUserPasswordRequest request) => await _uow.Request(request);

        public async Task<bool> ChangePassword(ChangePasswordRequest request)
        {
            await _uow.Request(request);
            return true;
        }

        public async Task<UserSession> Register(RegisterUserRequest request) => await _uow.Request(request);
    }
}
