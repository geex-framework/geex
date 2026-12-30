using System;
using System.Linq;
using System.Threading;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Validation;
using HotChocolate;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Geex.Extensions.MultiTenant.Gql;

internal sealed class TenantCodeErrorFilter(IHttpContextAccessor http) : IErrorFilter
{
    public IError OnError(IError error)
    {
        int? code = error.Exception switch
        {
            MongoCommandException command => command.Code,
            MongoWriteException { WriteConcernError: null } write => write.WriteError?.Code,
            MongoBulkWriteException<Tenant> { WriteConcernError: null, WriteErrors.Count: > 0 } batch
                when batch.WriteErrors.All(e => e.Code == batch.WriteErrors[0].Code) => batch.WriteErrors[0].Code,
            _ => null
        };
        if (code is not (112 or 11000)) return error;

        var context = http.HttpContext;
        if (context?.RequestServices.GetService<IUnitOfWork>()?.DbContext is not { } db) return error;
        var pending = db.MemoryDataCache[typeof(Tenant)].Values.OfType<Tenant>()
            .Where(t => t.ModifiedOn == default && !db.DbDataCache[typeof(Tenant)].ContainsKey(t.Id)).ToArray();
        if (pending.Length == 0) return error;

        // Built-in role writes can conflict before the other creator commits. Only a primary read
        // outside the aborted transaction can establish that a different tenant owns the code.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            ReadOnlySpan<int> delays = [0, 10, 20, 40, 80];
            foreach (var delay in delays)
            {
                if (deadline.Token.WaitHandle.WaitOne(delay)) break;
                if (pending.Any(tenant => tenant.HasCommittedDuplicateCode(deadline.Token)))
                    return error.RemoveExtensions().WithMessage(Tenant.DuplicateCodeMessage).WithCode(ValidateRule.ValidationErrorCode);
                if (code != 112) break;
            }
        }
        catch (Exception ex) when (ex is MongoException or TimeoutException or OperationCanceledException)
        {
            // The secondary lookup is best effort. Preserve the original write error.
        }
        return error;
    }
}
