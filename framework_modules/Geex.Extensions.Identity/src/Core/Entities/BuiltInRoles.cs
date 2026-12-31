using System.Collections.Generic;
using System.Linq;

namespace Geex.Extensions.Identity.Core.Entities;

public partial class Role
{
    public const string AdminCode = "admin";
    public const string UserCode = "user";

    public static (Role Admin, Role User) EnsureBuiltIns(IUnitOfWork work, IReadOnlyList<Role> existing)
    {
        var admin = Resolve(AdminCode);
        var user = Resolve(UserCode);
        admin ??= work.Attach(new Role(AdminCode, AdminCode, isStatic: true));
        if (user == null)
        {
            user = work.Attach(new Role(UserCode, UserCode, isStatic: true));
            if (!existing.Any(x => x.IsDefault)) user.MakeDefault();
        }
        admin.IsStatic = user.IsStatic = true;
        return (admin, user);

        Role? Resolve(string code)
        {
            var matches = existing.Where(role => role.Code == code).ToList();
            if (matches.Count > 1 || matches.Any(x => !x.IsEnabled))
                throw new BusinessException(GeexExceptionType.ValidationFailed,
                    message: $"角色 {code} 已停用或编码重复, 请先处理该角色再保存.");
            return matches.SingleOrDefault();
        }
    }
}
