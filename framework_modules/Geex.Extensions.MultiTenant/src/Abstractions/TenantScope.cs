using System;
using System.Linq;
using System.Linq.Expressions;

namespace Geex.MultiTenant;

/// <summary>按记录归属限定关联和业务查询, 保留调用方已有的数据过滤条件.</summary>
public static class TenantScope
{
    /// <summary>只有未选租户才表示宿主. 已指定的编码必须对应可用的租户.</summary>
    public static ITenant? RequireActiveSelection(this ICurrentTenant? selection)
    {
        if (string.IsNullOrEmpty(selection?.Code)) return null;
        var tenant = selection.Detail;
        if (tenant == null || tenant.Code != selection.Code)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "所选租户不存在, 请重新选择.");
        if (!tenant.IsEnabled)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "所选租户已停用, 请重新选择.");
        return tenant;
    }

    /// <summary>生成指定租户的匹配条件. 宿主包括未保存租户编码的历史记录.</summary>
    public static Expression<Func<T, bool>> For<T>(string? tenantCode) where T : ITenantFilteredEntity
        => string.IsNullOrEmpty(tenantCode)
            ? x => string.IsNullOrEmpty(x.TenantCode)
            : x => x.TenantCode == tenantCode;

    /// <summary>将查询限定到指定租户. 传入 null 或空串时只查询宿主记录.</summary>
    public static IQueryable<T> InTenant<T>(this IQueryable<T> query, string? tenantCode) where T : ITenantFilteredEntity
        => query.Where(For<T>(tenantCode));
}
