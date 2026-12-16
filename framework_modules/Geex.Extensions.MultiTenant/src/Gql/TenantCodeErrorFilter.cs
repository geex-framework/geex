using System;
using System.Linq;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Validation;
using HotChocolate;
using MongoDB.Driver;

namespace Geex.Extensions.MultiTenant.Gql;

internal sealed class TenantCodeErrorFilter : IErrorFilter
{
    public IError OnError(IError error)
    {
        // 并发创建可同时通过业务校验, 唯一索引在工作单元提交时裁决.
        if (error.Exception is MongoBulkWriteException<Tenant> conflict
            && conflict.WriteErrors.Count > 0 && conflict.WriteErrors.All(IsCodeConflict))
            return error.RemoveExtensions().WithMessage(Tenant.DuplicateCodeMessage).WithCode(ValidateRule.ValidationErrorCode);

        return error;
    }

    private static bool IsCodeConflict(BulkWriteError error)
    {
        if (error.Category != ServerErrorCategory.DuplicateKey) return false;
        if (error.Details?.TryGetValue("keyPattern", out var key) == true && key.IsBsonDocument)
            return key.AsBsonDocument.Contains(nameof(Tenant.Code));

        // 部分驱动版本只在批量写入的消息中保留索引名.
        return error.Message.Contains($" index: {nameof(Tenant.Code)}_1 dup key:", StringComparison.Ordinal);
    }
}
