using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Events;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Migrations;
using MediatX;

using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

using MongoDB.Entities;

using NetCasbin.Abstractions;

namespace Geex.Core.Authentication.Migrations
{
    public class _20210705110119_init_admin : DbMigration
    {
        /// <inheritdoc />
        public override long Number => long.Parse(this.GetType().Name.Split('_')[1]);

        public override async Task  UpgradeAsync(IUnitOfWork uow)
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
            var permissions = AppPermission.List.Select(x => x.Value);
            await uow.ServiceProvider.GetService<IRbacEnforcer>().SetPermissionsAsync(adminRole.Id, permissions);
            await uow.ServiceProvider.GetService<IUnitOfWork>().Notify(new PermissionChangedEvent(adminRole.Id, permissions.ToArray()));
        }
    }
}
