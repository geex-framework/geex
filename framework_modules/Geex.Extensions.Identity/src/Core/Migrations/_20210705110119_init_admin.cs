using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Identity;
using Geex.Extensions.Authorization;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Migrations;

namespace Geex.Core.Authentication.Migrations
{
    public class _20210705110119_init_admin : DbMigration
    {
        /// <inheritdoc />
        public override long Number => long.Parse(this.GetType().Name.Split('_')[1]);

        public override Task UpgradeAsync(IUnitOfWork uow)
        {
            User.InitializeHostAdministrator(new CreateUserRequest()
            {
                Nickname = "superAdmin",
                PhoneNumber = "15055555555",
                Email = "superAdmin@geex.com",
                Password = "superAdmin".ToMd5()
            }, uow);
            var (adminRole, userRole) = Role.EnsureBuiltIns(uow, []);

            var orgs = new List<Org>()
            {
                new Org("geex","geex", OrgTypeEnum.Default )
            };
            uow.Attach(orgs);

            var admin = uow.Create(new CreateUserRequest()
            {
                Username = "admin",
                Nickname = "admin",
                PhoneNumber = "13333333332",
                Email = "admin@geex.com",
                Password = "admin".ToMd5()
            });
            admin.AssignOrgs(orgs.Select(x => x.Code));
            admin.AssignRoles(adminRole.Id);
            var user = uow.Create(new CreateUserRequest()
            {
                Username = "user",
                Nickname = "user",
                PhoneNumber = "15555555555",
                Email = "user@geex.com",
                Password = "user".ToMd5()
            });
            user.AssignRoles(userRole.Id);
            user.AssignOrgs(orgs.Select(x => x.Code));
            adminRole.UpdateRole(new UpdateRoleRequest { Id = adminRole.Id, Revision = adminRole.Revision, PermissionRevision = uow.GetEnforcer().ReadRoleGrants(adminRole.Id).Revision, AllowedPermissions = AppPermission.List.ToList() });
            return Task.CompletedTask;
        }
    }
}
