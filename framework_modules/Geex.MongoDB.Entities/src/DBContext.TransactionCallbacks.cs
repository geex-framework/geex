using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace MongoDB.Entities;

public partial class DbContext
{
    /// <summary>Discard pending work after the unit of work rolls back. Internal write retries do not raise this event.</summary>
    public event Action? TransactionAborted;
    private readonly Dictionary<object, Func<Task>> _afterCommit = new();
    private Dictionary<object, Func<Task>>? _afterSave;
    private bool _transactionAborted;

    protected void ThrowIfTransactionAborted()
    {
        if (_transactionAborted) throw new InvalidOperationException("This unit of work was rolled back. Retry in a new unit of work.");
    }

    /// <summary>
    /// Run once after commit, or after a successful save when transactions are unavailable.
    /// A later registration for the same key replaces the pending action.
    /// </summary>
    public void AfterCommit(object key, Func<Task> action) => _afterCommit[key] = action;

    /// <summary>
    /// Wait for the next SaveChanges and its commit. Committing without a save
    /// does not publish changes that have only been made in memory.
    /// </summary>
    public void AfterSave(object key, Func<Task> action) => (_afterSave ??= new())[key] = action;

    private void EnlistSaveCallbacks()
    {
        if (_afterSave is null) return;
        foreach (var (key, callback) in _afterSave) AfterCommit(key, callback);
        _afterSave = null;
    }

    public async Task CommitTransactionAsync(CancellationToken cancellationToken = default)
    {
        await CommitMongoTransactionAsync(cancellationToken);
        await RunAfterCommitAsync();
    }

    private async Task CommitMongoTransactionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfTransactionAborted();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await Session.CommitTransactionAsync(cancellationToken);
                break;
            }
            catch (MongoException error) when (attempt < 2 && error.HasErrorLabel("UnknownTransactionCommitResult")) { }
        }
    }

    private async Task RunAfterCommitAsync()
    {
        IsInExplicitTransaction = false;
        _uncommittedRevisions = null;
        var callbacks = _afterCommit.Values.ToArray();
        _afterCommit.Clear();
        foreach (var action in callbacks)
        {
            try { await action(); }
            catch (Exception error) { Logger.LogError(error, "A post-commit action failed."); }
        }
    }

    public async Task AbortTransactionAsync(CancellationToken cancellationToken = default)
    {
        _afterCommit.Clear();
        _afterSave = null;
        _transactionAborted = true;
        IsInExplicitTransaction = false;
        _uncommittedRevisions = null;
        if (Session.IsInTransaction) await Session.AbortTransactionAsync(cancellationToken);
        TransactionAborted?.Invoke();
    }
}
