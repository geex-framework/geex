using System.Collections.Generic;
using System.Linq;

namespace Geex.MultiTenant;

public static class TenantPermissions
{
    public const string ManagementModule = "multiTenant";

    public static List<AppPermission> Catalog =>
        AppPermission.DynamicValues.Where(x => x.Mod != ManagementModule).OrderBy(x => x.Value).ToList();

    public static List<AppPermission> Available(ITenant? tenant)
    {
        var catalog = Catalog;
        if (tenant?.PermissionLimit is not { } limit) return catalog;
        var allowed = limit.ToHashSet();
        return catalog.Where(x => allowed.Contains(x.Value)).ToList();
    }

    public static List<AppPermission> Select(IEnumerable<AppPermission> selection)
    {
        var keys = selection.Select(x => x.Value).ToHashSet();
        var result = Catalog.Where(x => keys.Contains(x.Value)).ToList();
        if (result.Count != keys.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "只能选择可向租户开放的权限.");
        return result;
    }
}
