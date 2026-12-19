using System.Linq;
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
        // An insert in a transaction can lose the unique-index race as a write conflict.
        // Confirm a different committed tenant with the requested code outside the aborted session.
        if (error.Exception is not (MongoCommandException { Code: 112 or 11000 }
            or MongoWriteException { WriteError.Code: 112 or 11000 }
            or MongoBulkWriteException<Tenant>)) return error;
        var db = http.HttpContext?.RequestServices.GetService<IUnitOfWork>()?.DbContext;
        if (db == null) return error;
        foreach (var tenant in db.MemoryDataCache[typeof(Tenant)].Values.OfType<Tenant>())
        {
            if (tenant.ModifiedOn != default || db.DbDataCache[typeof(Tenant)].ContainsKey(tenant.Id)) continue;
            if (db.Collection<Tenant>().WithReadPreference(ReadPreference.Primary)
                .Find(x => x.Code == tenant.Code && x.Id != tenant.Id).Any())
                return error.RemoveExtensions().WithMessage(Tenant.DuplicateCodeMessage).WithCode(ValidateRule.ValidationErrorCode);
        }
        return error;
    }
}
