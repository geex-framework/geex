using Geex.Extensions.Identity.Core.Entities;
using HotChocolate;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Gql;

internal sealed class IdentityKeyErrorFilter : IErrorFilter
{
    public IError OnError(IError error)
    {
        if (error.Exception is not MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey } write)
            return error;

        var target = write.GetTrackedEntityType();
        string? message;
        if (target == typeof(Role))
            message = Matches(write.WriteError, nameof(Role.TenantCode), nameof(Role.Code)) == false
                ? null : "角色记录重复, 请核对当前租户的角色编码.";
        else if (target == typeof(User))
            message = UserConflict(write.WriteError);
        else return error;

        return message == null ? error : error.RemoveExtensions().WithMessage(message).WithCode(GeexExceptionType.Conflict.Value);
    }

    private static string? UserConflict(WriteError error)
    {
        var username = Matches(error, "UsernameScope", nameof(User.Username));
        if (username == null) return "用户名/手机号/邮箱与已有账号重复, 请核对后修改.";
        if (username == true) return "用户记录重复, 请核对用户名.";
        if (Matches(error, nameof(User.TenantCode), nameof(User.PhoneNumber)) == true) return "手机号已存在, 请修改.";
        if (Matches(error, nameof(User.TenantCode), nameof(User.Email)) == true) return "邮箱已存在, 请修改.";
        return null;
    }

    // 部分驱动仅报告重复键类别. 已知冲突属于其他索引时交给对应的错误处理器.
    private static bool? Matches(WriteError error, string scope, string field)
    {
        if (error.Details?.TryGetValue("keyPattern", out var pattern) != true) return null;
        return pattern.IsBsonDocument && pattern.AsBsonDocument.ElementCount == 2 &&
            pattern.AsBsonDocument.Contains(scope) && pattern.AsBsonDocument.Contains(field);
    }
}
