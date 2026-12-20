using System.Linq;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Validation;
using HotChocolate;
using MongoDB.Driver;

namespace Geex.Extensions.Identity.Gql;

internal sealed class IdentityKeyErrorFilter : IErrorFilter
{
    public IError OnError(IError error) => error.Exception switch
    {
        MongoBulkWriteException<Role> roles when Duplicate(roles, nameof(Role.TenantCode), nameof(Role.Code)) =>
            error.RemoveExtensions().WithMessage("角色记录重复, 请核对当前租户的角色编码.").WithCode(GeexExceptionType.Conflict.Value),
        MongoBulkWriteException<Org> orgs when Duplicate(orgs, "CodeScope", nameof(Org.Code)) =>
            error.RemoveExtensions().WithMessage("组织记录重复, 请核对当前租户的组织编码.").WithCode(ValidateRule.ValidationErrorCode),
        MongoBulkWriteException<User> users when Duplicate(users, "UsernameScope", nameof(User.Username)) =>
            error.RemoveExtensions().WithMessage("用户记录重复, 请核对用户名.").WithCode(GeexExceptionType.Conflict.Value),
        _ => error
    };

    // 部分驱动仅提供重复键类别. 有结构化键时, 其他索引的冲突交给对应的错误处理器.
    private static bool Duplicate<T>(MongoBulkWriteException<T> exception, string scope, string field)
        => exception.WriteErrors.Count != 0 && exception.WriteErrors.All(error =>
            error.Category == ServerErrorCategory.DuplicateKey &&
            (error.Details?.TryGetValue("keyPattern", out var pattern) != true ||
             pattern.IsBsonDocument && pattern.AsBsonDocument.ElementCount == 2 &&
             pattern.AsBsonDocument.Contains(scope) && pattern.AsBsonDocument.Contains(field)));
}
