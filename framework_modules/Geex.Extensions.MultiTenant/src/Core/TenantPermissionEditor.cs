using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.MultiTenant;

namespace Geex.Extensions.MultiTenant.Core;

public sealed record TenantBuiltInRole(string Code, string Name, bool IsStatic, bool IsEnabled, int MemberCount);

public sealed record TenantPermissionEditor(string[] AvailablePermissions, string[] AllowedPermissions,
    bool RequiresConfirmation, string Version, TenantBuiltInRole[] Roles, string? TenantName, string? TenantRevision)
{
    internal static TenantPermissionEditor Read(IUnitOfWork work, Tenant? tenant)
    {
        var catalog = TenantPermissions.Catalog.Select(p => p.Value).ToArray();
        if (tenant == null) return new(catalog, catalog, false, "", [], null, null);

        var allowed = TenantPermissions.Available(tenant).Select(p => p.Value).ToArray();
        if (tenant.PermissionLimit != null)
            return new(catalog, allowed, false, tenant.ReviewRevision, [], tenant.Name, tenant.ReviewRevision);

        using var current = work.GetCurrentTenant()!.Change(tenant.Code);
        var roles = work.Query<Role>().InTenant(tenant.Code)
            .Where(r => r.Code == Role.AdminCode || r.Code == Role.UserCode).ToList().OrderBy(r => r.Id).ToArray();
        var ids = roles.Select(x => x.Id).ToList();
        var users = work.Query<IUser>().InTenant(tenant.Code)
            .Where(u => u.RoleIds.Any(id => ids.Contains(id))).Select(u => new { u.Id, u.RoleIds }).ToList();
        var snapshot = roles.Select(role => new
        {
            role.Id, role.Code, role.Name, role.IsStatic, role.IsEnabled, role.IsDefault,
            Members = users.Where(u => u.RoleIds.Contains(role.Id)).Select(u => u.Id).Order().ToArray()
        }).ToArray();
        // Reconfirm if the legacy role or its membership changed after the host saw the preview.
        var version = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { tenant.Id, tenant.Revision, snapshot }));
        return new(catalog, allowed, true, Convert.ToHexString(version),
            snapshot.Select(r => new TenantBuiltInRole(r.Code, r.Name, r.IsStatic, r.IsEnabled, r.Members.Length)).ToArray(), tenant.Name, tenant.ReviewRevision);
    }
}
