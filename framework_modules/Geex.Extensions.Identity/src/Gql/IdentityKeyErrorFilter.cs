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
        if (target == typeof(DefaultRoleSelection))
            return WriteConflictException.Format(error, WriteConflictReason.SelectionChanged, "默认角色已变化, 请刷新后重试.");
        if (target == typeof(Role) && Matches(write.WriteError, nameof(Role.TenantCode), nameof(Role.Code)) != false)
            return Duplicate("角色记录重复, 请核对当前租户的角色编码.", "code");
        if (target != typeof(User)) return error;
        var username = Matches(write.WriteError, "UsernameScope", nameof(User.Username));
        var field = username switch
        {
            null => write.GetDuplicateField(),
            true => nameof(User.Username),
            _ when Matches(write.WriteError, nameof(User.TenantCode), nameof(User.PhoneNumber)) == true => nameof(User.PhoneNumber),
            _ when Matches(write.WriteError, nameof(User.TenantCode), nameof(User.Email)) == true => nameof(User.Email),
            _ => null
        };
        return field switch
        {
            nameof(User.Username) => Duplicate("用户记录重复, 请核对用户名.", "username"),
            nameof(User.PhoneNumber) => Duplicate("手机号已存在, 请修改.", "phoneNumber"),
            nameof(User.Email) => Duplicate("邮箱已存在, 请修改.", "email"),
            _ when username == null => Duplicate("用户名/手机号/邮箱与已有账号重复, 请核对后修改.", null),
            _ => error
        };

        IError Duplicate(string message, string? field) =>
            WriteConflictException.Format(error, WriteConflictReason.DuplicateValue, message, field);
    }

    // 部分驱动仅报告重复键类别. 已知冲突属于其他索引时交给对应的错误处理器.
    private static bool? Matches(WriteError error, string scope, string field)
    {
        if (error.Details?.TryGetValue("keyPattern", out var pattern) != true) return null;
        return pattern.IsBsonDocument && pattern.AsBsonDocument.ElementCount == 2 &&
            pattern.AsBsonDocument.Contains(scope) && pattern.AsBsonDocument.Contains(field);
    }
}
