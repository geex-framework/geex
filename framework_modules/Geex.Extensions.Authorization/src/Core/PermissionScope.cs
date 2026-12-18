using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication;
using Geex.MultiTenant;
using MongoDB.Entities;

namespace Geex.Extensions.Authorization.Core;

// Always resolve the owner of the target, including when a host member edits another tenant's role.
public sealed class PermissionScope
{
    internal ITenant? Tenant { get; }
    private readonly HashSet<string>? _keys;

    private PermissionScope(IUnitOfWork work, string? tenantCode)
    {
        if (string.IsNullOrEmpty(tenantCode)) return;
        if (DB.InterfaceCache.ContainsKey(typeof(ITenant)))
            Tenant = work.Query<ITenant>().FirstOrDefault(x => x.Code == tenantCode);
        _keys = TenantPermissions.Available(Tenant).Select(x => x.Value).ToHashSet();
    }

    public static PermissionScope ForTenant(IUnitOfWork work, string? code) => new(work, code);

    internal static PermissionScope ForSubject(IUnitOfWork work, string subject)
    {
        if (DB.InterfaceCache.ContainsKey(typeof(IAuthUser)) &&
            work.Query<IAuthUser>().Where(x => x.Id == subject).Select(x => new { x.TenantCode }).FirstOrDefault() is { } user)
            return new(work, user.TenantCode);
        var role = DB.InterfaceCache.ContainsKey(typeof(IAuthRole))
            ? work.Query<IAuthRole>().Where(x => x.Id == subject).Select(x => new { x.TenantCode }).FirstOrDefault() : null;
        return new(work, role?.TenantCode);
    }

    public string[] Available => (_keys ?? AppPermission.DynamicValues.Select(x => x.Value).ToHashSet()).Order().ToArray();

    public void Require(IEnumerable<string> keys)
    {
        if (_keys != null && keys.Any(key => !_keys.Contains(key)))
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: "授权包含租户未开放的权限, 请刷新后重试.");
    }

    internal bool Restricted => _keys != null;

    internal bool Allows(string key) => _keys == null || _keys.Contains(key);

    internal bool Allows(string mod, string obj, string field) =>
        _keys == null || (mod == "*"
            ? AppPermission.DynamicValues.Any(p => p.Obj == obj && p.Field == field && _keys.Contains(p.Value))
            : _keys.Contains($"{mod}_{obj}_{field}"));

    internal void TrackWrite()
    {
        // Serialize authorization changes with edits to the ceiling, even for a first grant.
        Tenant?.MarkRevisionChanged();
    }
}
