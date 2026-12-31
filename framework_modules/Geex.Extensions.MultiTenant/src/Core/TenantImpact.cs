using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Geex.Extensions.Identity;
using Geex.MultiTenant;

namespace Geex.Extensions.MultiTenant.Core;

public sealed record TenantImpact(string Code, string Name, bool IsEnabled, int UserCount, int EnabledUserCount, int OrgCount, int RoleCount, string Version)
{
    public static TenantImpact Read(IUnitOfWork work, string code)
    {
        var tenant = work.Query<ITenant>().FirstOrDefault(x => x.Code == code)
            ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"租户不存在[{code}]");
        return Read(work, tenant);
    }

    internal static TenantImpact Read(IUnitOfWork work, ITenant tenant)
    {
        var code = tenant.Code;
        using var scope = work.GetCurrentTenant()!.Change(code);
        // 相同人数也可能已换人. 只投影可用状态和身份, 摘要不受查询顺序影响.
        var users = work.Query<IUser>().Where(x => x.TenantCode == code)
            .Select(x => new { x.Id, x.IsEnable }).ToList().OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
        var orgs = work.Query<IOrg>().Where(x => x.TenantCode == code).Select(x => x.Id).ToList().Order(StringComparer.Ordinal).ToArray();
        var roles = work.Query<IRole>().Where(x => x.TenantCode == code).Select(x => x.Id).ToList().Order(StringComparer.Ordinal).ToArray();
        var version = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            tenant.Id, tenant.Revision, tenant.IsEnabled, users, orgs, roles
        }));
        return new(tenant.Code, tenant.Name, tenant.IsEnabled, users.Length, users.Count(x => x.IsEnable), orgs.Length, roles.Length, Convert.ToHexString(version));
    }
}
