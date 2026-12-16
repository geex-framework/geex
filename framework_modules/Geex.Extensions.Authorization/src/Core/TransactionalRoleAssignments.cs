using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization.Core.Casbin;
using MongoDB.Driver;

namespace Geex.Extensions.Authorization.Core;

public sealed class TransactionalRoleAssignments
{
    private readonly IUnitOfWork _uow;
    private readonly IRbacEnforcer _enforcer;
    private readonly Dictionary<(string Type, string Subject), CasbinRule[]> _pending = new();

    public TransactionalRoleAssignments(IUnitOfWork uow, IRbacEnforcer enforcer)
    {
        _uow = uow;
        _enforcer = enforcer;
        uow.DbContext.PersistingTransaction += Persist;
        uow.DbContext.TransactionAborted += _pending.Clear;
    }

    public void Set(string userId, IEnumerable<string> roles) =>
        _pending[("g", userId)] = roles.Distinct().Select(role => new CasbinRule
        {
            PType = "g", V0 = userId, V1 = role, CreatedOn = DateTimeOffset.UtcNow
        }).ToArray();

    internal void SetPermissions(string subject, IEnumerable<AppPermission> permissions) =>
        _pending[("p", subject)] = permissions.Select(permission => new CasbinRule
        {
            PType = "p", V0 = subject, V1 = permission.Mod, V2 = permission.Obj,
            V3 = permission.Field, CreatedOn = DateTimeOffset.UtcNow
        }).ToArray();

    private async Task Persist(CancellationToken cancellationToken)
    {
        if (_pending.Count == 0) return;
        var context = _uow.DbContext;
        if (!context.Session.IsInTransaction)
            throw new InvalidOperationException("Role and permission assignments require a database transaction.");
        var snapshot = _pending.ToArray();
        var collection = context.Collection<CasbinRule>();
        foreach (var ((type, subject), rules) in snapshot)
        {
            await collection.DeleteManyAsync(context.Session,
                x => x.PType == type && x.V0 == subject, cancellationToken: cancellationToken);
            if (rules.Length != 0)
                await collection.InsertManyAsync(context.Session, rules, cancellationToken: cancellationToken);
        }
        context.AfterCommit(this, async () =>
        {
            _pending.Clear();
            if (snapshot.Any(x => x.Key.Type == "p"))
                _enforcer.Reload();
            else
                foreach (var entry in snapshot) await _enforcer.ReloadUserRoles(entry.Key.Subject);
        });
    }
}
