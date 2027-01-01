using System.Linq;
using Geex.Extensions.Messaging.Core.Entities;
using HotChocolate;
using MongoDB.Driver;

namespace Geex.Extensions.Messaging.Gql;

internal sealed class DeliveryErrorFilter : IErrorFilter
{
    public IError OnError(IError error) =>
        error.Exception is MongoBulkWriteException<MessageDistribution> deliveries &&
        deliveries.WriteErrors.Count > 0 && deliveries.WriteErrors.All(e => e.Category == ServerErrorCategory.DuplicateKey)
            ? error.RemoveExtensions().WithMessage("投递记录已发生变化, 请刷新后核对.").WithCode(GeexExceptionType.Conflict.Value)
            : error;
}
