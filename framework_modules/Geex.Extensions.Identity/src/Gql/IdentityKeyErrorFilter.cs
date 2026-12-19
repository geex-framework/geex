using System;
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
        MongoBulkWriteException<Org> orgs when Duplicate(orgs, "CodeScope", nameof(Org.Code)) =>
            error.RemoveExtensions().WithMessage("当前租户中已存在此组织编码.").WithCode(ValidateRule.ValidationErrorCode),
        MongoBulkWriteException<User> users when Duplicate(users, "UsernameScope", nameof(User.Username)) =>
            error.RemoveExtensions().WithMessage("用户名已存在.").WithCode(GeexExceptionType.Conflict.Value),
        _ => error
    };

    private static bool Duplicate<T>(MongoBulkWriteException<T> exception, string scope, string field)
        => exception.WriteErrors.Count != 0 && exception.WriteErrors.All(error =>
            error.Category == ServerErrorCategory.DuplicateKey &&
            (error.Details?.TryGetValue("keyPattern", out var pattern) == true && pattern.IsBsonDocument
                ? pattern.AsBsonDocument.Contains(scope) && pattern.AsBsonDocument.Contains(field)
                : error.Message.Contains($" index: {scope}_1_{field}_1 dup key:", StringComparison.Ordinal)));
}
