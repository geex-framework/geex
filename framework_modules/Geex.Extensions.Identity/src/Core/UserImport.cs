using System;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core;

internal static class UserImport
{
    private const string EmptyPasswordDigest = "d41d8cd98f00b204e9800998ecf8427e";

    public static (List<CreateUserRequest> Users, List<UserImportError> Errors) Prepare(
        IUnitOfWork uow, ImportUsersRequest request)
    {
        var rows = request.Rows;
        if (rows is not { Count: > 0 } || rows.Any(x => x is null || x.RowNumber < 2)
            || rows.Select(x => x.RowNumber).Distinct().Count() != rows.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请提供从第 2 行开始且行号唯一的用户数据.");

        var tenant = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? "";
        var validator = uow.ServiceProvider.GetRequiredService<IUserCreationValidator>();
        var orgCodes = rows.SelectMany(x => x.OrgCodes ?? []).Distinct().ToList();
        var roleCodes = rows.SelectMany(x => x.RoleCodes ?? []).Distinct().ToList();
        var orgs = uow.Query<IOrg>().InTenant(tenant).Where(x => orgCodes.Contains(x.Code)).ToList().ToLookup(x => x.Code);
        var roles = uow.Query<IRole>().InTenant(tenant).Where(x => roleCodes.Contains(x.Code)).ToList().ToLookup(x => x.Code);
        var usernames = rows.ToLookup(x => x.Username);
        var phones = rows.ToLookup(x => x.PhoneNumber);
        var emails = rows.ToLookup(x => x.Email);
        List<CreateUserRequest> users = [];
        List<UserImportError> errors = [];
        foreach (var row in rows)
        {
            void Error(string message) => errors.Add(new(row.RowNumber, message));
            if (row.Password is not { Length: 32 } || !row.Password.All(char.IsAsciiHexDigit)
                || row.Password.Equals(EmptyPasswordDigest, StringComparison.OrdinalIgnoreCase))
                Error("请填写有效的初始密码.");
            if (usernames[row.Username].Count() > 1) Error("文件内用户名重复.");
            if (!string.IsNullOrEmpty(row.Username) && phones[row.Username].Any(other => other.RowNumber != row.RowNumber))
                Error("用户名不能与文件中其他用户的手机号相同.");
            if (!string.IsNullOrEmpty(row.PhoneNumber) && phones[row.PhoneNumber].Count() > 1) Error("文件内手机号重复.");
            if (!string.IsNullOrEmpty(row.Email) && emails[row.Email].Count() > 1) Error("文件内邮箱重复.");
            var user = new CreateUserRequest
            {
                Username = row.Username, Password = row.Password, Nickname = row.Nickname,
                PhoneNumber = row.PhoneNumber, Email = row.Email, OrgCodes = (row.OrgCodes ?? []).Distinct().ToList(),
                RoleIds = []
            };
            foreach (var code in user.OrgCodes)
                if (orgs[code].Count() != 1) Error($"组织编码不存在或不可访问: {code}.");
            foreach (var code in (row.RoleCodes ?? []).Distinct())
            {
                if (roles[code].Count() != 1) Error($"角色编码不存在或不可访问: {code}.");
                else user.RoleIds.Add(roles[code].Single().Id);
            }
            try
            {
                User.ValidateCreation(user, validator);
            }
            catch (BusinessException ex)
            {
                Error(ex.Message);
            }
            users.Add(user);
        }
        return (users, errors);
    }
}
