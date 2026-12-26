using System.Threading.Tasks;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.AuditLogs.Gql;

public sealed class AuditLogMutation : MutationExtension<AuditLogMutation>
{
    private readonly IUnitOfWork _uow;

    public AuditLogMutation(IUnitOfWork uow)
    {
        _uow = uow;
    }

    protected override void Configure(IObjectTypeDescriptor<AuditLogMutation> descriptor)
    {
        descriptor.Field(x => x.DeleteAuditLogs(default)).Authorize(AuditLogsPermission.Delete);
        base.Configure(descriptor);
    }

    public Task<long> DeleteAuditLogs(string[] ids)
        => _uow.DeleteAsync<AuditLog>(ids);
}
