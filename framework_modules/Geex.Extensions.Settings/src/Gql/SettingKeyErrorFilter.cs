using System.Linq;
using Geex.Extensions.Settings.Core;
using HotChocolate;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.Settings.Gql;

internal sealed class SettingKeyErrorFilter : IErrorFilter
{
    public IError OnError(IError error)
    {
        if (error.Exception is not MongoBulkWriteException<Setting> failure ||
            failure.WriteConcernError != null || failure.WriteErrors.Count == 0 ||
            !failure.WriteErrors.All(IsDuplicateOverride))
            return error;

        return error.RemoveExtensions().WithCode(GeexExceptionType.Conflict.Value)
            .WithMessage("该设置已被其他请求修改, 请刷新后重试.");
    }

    private static bool IsDuplicateOverride(BulkWriteError error)
    {
        if (error.Category != ServerErrorCategory.DuplicateKey) return false;
        // 驱动可能只提供重复键类别. 有结构化键时, 仅处理覆盖值索引.
        if (error.Details?.TryGetValue("keyPattern", out var pattern) != true) return true;
        var key = Setting.SettingBsonConfig.OverrideKey(Builders<Setting>.IndexKeys);
        return pattern.Equals(key.Render(BsonSerializer.LookupSerializer<Setting>(), BsonSerializer.SerializerRegistry));
    }
}
