using System;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication;
using System.Threading.Tasks;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Gql.Types;
using Geex.Requests;
using HotChocolate.Data.Filters;
using HotChocolate.Types;

namespace Geex.Extensions.AuditLogs.Gql;

public record LoginActivity(DateTimeOffset SignedInAt, LoginProviderEnum LoginProvider, string? ClientIp);

public sealed class AuditLogQuery : QueryExtension<AuditLogQuery>
{
    private readonly IUnitOfWork _uow;

    public AuditLogQuery(IUnitOfWork uow)
    {
        _uow = uow;
    }

    protected override void Configure(IObjectTypeDescriptor<AuditLogQuery> descriptor)
    {
        descriptor.Field(x => x.AuditLogs())
            .UseOffsetPaging<ObjectType<AuditLog>>()
            .UseFiltering<AuditLog>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.TraceId);
                x.Field(y => y.OperationName);
                x.Field(y => y.OperationType);
                x.Field(y => y.OperatorId);
                x.Field(y => y.ClientIp);
                x.Field(y => y.IsSuccess);
                x.Field(y => y.TenantCode);
                x.Field(y => y.CreatedOn);
            })
            .UseSorting<AuditLog>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.CreatedOn);
                x.Field(y => y.ModifiedOn);
                x.Field(y => y.OperationType);
                x.Field(y => y.TraceId);
                x.Field(y => y.OperationName);
                x.Field(y => y.Operation);
                x.Field(y => y.IsSuccess);
                x.Field(y => y.OperatorId);
                x.Field(y => y.TenantCode);
                x.Field(y => y.ClientIp);
            })
            .Authorize(AuditLogsPermission.Query);
        base.Configure(descriptor);
    }

    public IReadOnlyList<LoginActivity> MyRecentLogins()
    {
        var userId = _uow.GetCurrentUser()?.UserId;
        if (string.IsNullOrEmpty(userId)) return [];
        return _uow.Query<AuditLog>().Where(x => x.LoginUserId == userId && x.IsSuccess && x.LoginProvider != null)
            .OrderByDescending(x => x.CreatedOn).Take(20)
            .Select(x => new LoginActivity(x.CreatedOn, x.LoginProvider!, x.ClientIp)).ToList();
    }

    public Task<IQueryable<AuditLog>> AuditLogs()
        => Task.FromResult(_uow.Query<AuditLog>().AsQueryable());
}
