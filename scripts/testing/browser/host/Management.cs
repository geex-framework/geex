using Geex;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Backups;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Mocking;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Settings;
using Geex.MultiTenant;
using Geex.Tests.FeatureTests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

internal static class Management
{
    public static async Task SeedHostRole(IServiceProvider services, string password)
    {
        using var scope = services.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var editor = work.Create(new CreateUserRequest { Username = "hosteditor", Password = password });
        var role = work.Create(new CreateRoleRequest { RoleCode = "stock", RoleName = "盘点员" });
        await work.SaveChanges();
        await work.Request(new AuthorizeRequest
        {
            Target = editor.Id, AuthorizeTargetType = AuthorizeTargetType.User,
            AllowedPermissions = [AuthorizationPermission.Authorize, IdentityPermission.RolePermission.Query, SettingsPermission.Edit],
            PermissionRevision = work.GetEnforcer().ReadUserGrants(editor.Id).Revision
        });
        await work.SaveChanges();
        // Simulate a grant saved while the tenant module was still installed.
        await work.DbContext.Collection<CasbinRule>().InsertOneAsync(new CasbinRule
        {
            PType = "p", V0 = role.Id, V1 = TenantPermissions.ManagementModule, V2 = "query", V3 = "tenants",
            CreatedOn = DateTimeOffset.UtcNow
        });
    }

    public static async Task Seed(IServiceProvider services, string password)
    {
        foreach (var code in new[] { "scan-link", "scan-existing", "scan-unlinked", "scan-policy" })
        {
            FakeWechatApiClient.WebCodes[code] = new()
            {
                OpenId = code == "scan-policy" ? "pending-reader" : "receiving-reader",
                AccessToken = "test-" + code, ErrCode = "0"
            };
        }
        await Employee("policyeditor", SettingsPermission.Edit);
        await Employee("cashier", PaymentsPermission.Query, PaymentsPermission.ProcessRefunds);
        await Employee("cashiertwo", PaymentsPermission.Query, PaymentsPermission.ProcessRefunds);
        await Employee("paydesk", PaymentsPermission.Query, PaymentsPermission.ProcessPayments);
        await Employee("payreview", PaymentsPermission.Query, PaymentsPermission.ConfirmReview);
        await Employee("archivist", BackupsPermission.Query, BackupsPermission.Create, BackupsPermission.Expire);
        await Employee("observer", BackupsPermission.Query);
        await Employee("tenantmanager", MultiTenantPermission.TenantPermission.Query, MultiTenantPermission.TenantPermission.Edit);
        await Employee("siteops", MultiTenantPermission.TenantPermission.Query, MultiTenantPermission.TenantPermission.Create,
            MultiTenantPermission.TenantPermission.Edit);
        await Employee("peopleops", IdentityPermission.UserPermission.Query, IdentityPermission.UserPermission.Edit,
            IdentityPermission.OrgPermission.Query, IdentityPermission.RolePermission.Query);
        await Employee("onboarding", IdentityPermission.UserPermission.Query, IdentityPermission.UserPermission.Import,
            IdentityPermission.UserPermission.AssignOrgs, IdentityPermission.UserPermission.AssignRoles,
            IdentityPermission.OrgPermission.Query, IdentityPermission.RolePermission.Query);
        await Employee("planner", IdentityPermission.OrgPermission.Query, IdentityPermission.OrgPermission.Create,
            IdentityPermission.OrgPermission.Delete);
        await Employee("dockplanner", IdentityPermission.OrgPermission.Query, IdentityPermission.OrgPermission.Create);
        await SeedDispatch(services, password);

        using var scope = services.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Create(new CreateRoleRequest { RoleCode = "arrival", RoleName = "收货员" });
        await work.SaveChanges();
        // Mock checkout URLs require an HTTP request. Only the payment fixture uses these deposits.
        if (services.GetService<MockingModuleOptions>()?.Enabled == true) return;
        foreach (var subject in new[] { "周转箱押金", "冷链箱押金", "托盘押金" })
        {
            var deposit = (await work.Request(new CreatePaymentRequest
            {
                RequestNo = Guid.NewGuid().ToString("N"), Amount = 100m, Subject = subject
            })).Payment;
            await work.SaveChanges();
            await work.Request(new CompletePaymentRequest(deposit.ClientSn, "deposit-" + deposit.ClientSn));
            await work.SaveChanges();
        }

        await work.Request(new CreatePaymentRequest
        {
            RequestNo = Guid.NewGuid().ToString("N"), Amount = 65m, Subject = "加急配送费"
        });
        await work.SaveChanges();

        async Task Employee(string username, params AppPermission[] permissions)
        {
            using var account = services.CreateScope();
            var unit = account.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = unit.Create(new CreateUserRequest { Username = username, Password = password });
            await unit.SaveChanges();
            await unit.Request(new AuthorizeRequest
            {
                Target = user.Id, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [.. permissions],
                PermissionRevision = unit.GetEnforcer().ReadUserGrants(user.Id).Revision
            });
            await unit.SaveChanges();
        }
    }

    private static async Task SeedDispatch(IServiceProvider services, string password)
    {
        using var scope = services.CreateScope();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("dispatch");
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var source = work.Attach(new Org("packing", "装箱组"));
        var returns = work.Attach(new Org("returns", "退货组"));
        work.Attach(new Org("inspection", "质检组"));
        var supervisor = work.Create(new CreateRoleRequest
        {
            RoleCode = "supervisor", RoleName = "调度员",
            AllowedPermissions = new List<AppPermission>
            {
                IdentityPermission.UserPermission.Query, IdentityPermission.OrgPermission.Query,
                IdentityPermission.UserPermission.AssignOrgs
            }
        });
        await work.SaveChanges();
        var admin = work.Query<Role>().Single(x => x.Code == Role.AdminCode);
        work.Create(new CreateUserRequest { Username = "rosteradmin", Password = password, RoleIds = [admin.Id] });
        work.Create(new CreateUserRequest { Username = "shiftlead", Password = password, RoleIds = [supervisor.Id] });
        work.Create(new CreateUserRequest { Username = "returnsclerk", Password = password, Organizations = [new(returns.Id, returns.Code)] });
        foreach (var username in new[] { "forklift", "sorter" })
            work.Create(new CreateUserRequest { Username = username, Password = password, Organizations = [new(source.Id, source.Code)] });
        await work.SaveChanges();
    }
}
