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

    public static UserImportPreview Preview(IUnitOfWork uow, List<UserImportRow> rows)
    {
        var (_, errors, references) = Prepare(uow, rows, null);
        return new(errors, errors.Count == 0 ? references : null);
    }

    public static (List<CreateUserRequest> Users, List<UserImportError> Errors) Prepare(IUnitOfWork uow, ImportUsersRequest request)
    {
        var (users, errors, _) = Prepare(uow, request.Rows, request.References ?? new([], []));
        return (users, errors);
    }

    private static (List<CreateUserRequest> Users, List<UserImportError> Errors, UserImportReferences References)
        Prepare(IUnitOfWork uow, List<UserImportRow> rows, UserImportReferences? expected)
    {
        if (rows is not { Count: > 0 } || rows.Any(x => x is null || x.RowNumber < 2)
            || rows.Select(x => x.RowNumber).Distinct().Count() != rows.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请提供从第 2 行开始且行号唯一的用户数据.");

        var tenant = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? "";
        var validator = uow.ServiceProvider.GetRequiredService<IUserCreationValidator>();
        var orgCodes = rows.SelectMany(x => x.OrgCodes ?? []).Distinct().ToList();
        var roleCodes = rows.SelectMany(x => x.RoleCodes ?? []).Distinct().ToList();
        var orgs = uow.Query<IOrg>().InTenant(tenant).Where(x => orgCodes.Contains(x.Code)).ToList().ToLookup(x => x.Code);
        var roles = uow.Query<IRole>().InTenant(tenant).Where(x => roleCodes.Contains(x.Code)).ToList().ToLookup(x => x.Code);
        var expectedOrgs = expected?.Organizations.ToLookup(x => x.Code, x => x.Id);
        var expectedRoles = expected?.Roles.ToLookup(x => x.Code, x => x.Id);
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
                PhoneNumber = row.PhoneNumber, Email = row.Email, Organizations = [],
                RoleIds = []
            };
            foreach (var code in (row.OrgCodes ?? []).Distinct())
            {
                if (orgs[code].Count() != 1) Error($"组织编码不存在或不可访问: {code}.");
                else
                {
                    var org = orgs[code].Single();
                    if (expectedOrgs != null && !expectedOrgs[code].SequenceEqual([org.Id]))
                        Error($"组织编码 {code} 未预检或对应组织已变化, 请重新预检.");
                    user.Organizations.Add(new(org.Id, code));
                }
            }
            foreach (var code in (row.RoleCodes ?? []).Distinct())
            {
                if (roles[code].Count() != 1) Error($"角色编码不存在或不可访问: {code}.");
                else
                {
                    var role = roles[code].Single();
                    if (expectedRoles != null && !expectedRoles[code].SequenceEqual([role.Id]))
                        Error($"角色编码 {code} 未预检或对应角色已变化, 请重新预检.");
                    user.RoleIds.Add(role.Id);
                }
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
        return (users, errors, new(
            orgs.SelectMany(group => group).Select(org => new OrganizationReference(org.Id, org.Code)).ToList(),
            roles.SelectMany(group => group).Select(role => new RoleReference(role.Id, role.Code)).ToList()));
    }
}
