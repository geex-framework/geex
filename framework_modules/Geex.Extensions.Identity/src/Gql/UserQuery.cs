using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Gql.Types;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Core.Handlers;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class UserQuery : QueryExtension<UserQuery>
    {
        private readonly IUnitOfWork _uow;
        private readonly ICurrentUser _currentUser;

        public UserQuery(IUnitOfWork uow, ICurrentUser currentUser)
        {
            this._uow = uow;
            this._currentUser = currentUser;
        }

        protected override void Configure(IObjectTypeDescriptor<UserQuery> descriptor)
        {
            descriptor.Field(x => x.Users())

            .UseOffsetPaging<InterfaceType<IUser>>()
            .UseFiltering<IUser>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Username);
                x.Field(y => y.Nickname);
                x.Field(y => y.IsEnable);
                x.Field(y => y.PhoneNumber);
                x.Field(y => y.CreatedOn);
                x.Field(y => y.OrgCodes);
                x.Field(y => y.TenantCode);
                x.Field(y => y.RoleIds);
                x.Field(y => y.Id);
            })
            .UseSorting<IUser>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.CreatedOn);
            })
            //.Authorize()
            ;
            descriptor.Field(x => x.UsersCache()).AllowAnonymous();
            descriptor.Field(x => x.UserChangeRecords(default!)).UseOffsetPaging<UserChangeRecord.Graph>()
                .Authorize(IdentityPermission.UserPermission.Query);
            descriptor.Field(x => x.PreviewUserImport(default!)).Authorize(IdentityPermission.UserPermission.Import);
            descriptor.Field(x => x.PreviewOrganizationMemberTransfer(default!)).Authorize(IdentityPermission.UserPermission.AssignOrgs);
            descriptor.Field(x => x.UserHandoverItems(default!, default)).Authorize(IdentityPermission.UserPermission.Query);
            base.Configure(descriptor);
        }

        /// <summary>
        /// 列表获取User
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<IQueryable<IUser>> Users()
        {
            return _uow.VisibleUsers(_currentUser);
        }

        public async Task<IQueryable<IUser>> UsersCache()
        {
            if (string.IsNullOrEmpty(_currentUser.UserId))
            {
                return Enumerable.Empty<IUser>().AsQueryable();
            }

            return await Users();
        }

        public async Task<IUser?> CurrentUser()
        {
            var userId = _currentUser.UserId;
            if (userId == null) return default;
            var user = _uow.Query<IUser>().GetById(userId);
            return user;
        }

        public async Task<UserImportResult> PreviewUserImport(ImportUsersRequest request)
        {
            await _uow.RequireAssignmentPermissions(request);
            return new(0, UserImport.Prepare(_uow, request).Errors);
        }

        public List<OrganizationMemberTransfer> PreviewOrganizationMemberTransfer(TransferOrganizationMembersRequest request)
            => UserHandler.PrepareTransfer(_uow, request).Select(x => x.Transfer).ToList();

        public async Task<List<UserHandoverItem>> UserHandoverItems(string userId, CancellationToken cancellationToken)
        {
            var user = _uow.FindVisibleUser(_currentUser, userId);
            List<UserHandoverItem> items = [];
            foreach (var check in _uow.ServiceProvider.GetServices<IUserHandoverCheck>())
                items.AddRange(await check.CheckAsync(user, cancellationToken));
            return items;
        }

        public IQueryable<UserChangeRecord> UserChangeRecords(string userId)
        {
            var user = _uow.FindVisibleUser(_currentUser, userId);
            return _uow.Query<UserChangeRecord>().InTenant(user.TenantCode).Where(x => x.UserId == user.Id)
                .OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id);
        }
    }
}
