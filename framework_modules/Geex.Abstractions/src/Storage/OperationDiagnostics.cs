using System;
using System.Diagnostics;
using System.Threading;

namespace Geex.Storage;

// AsyncLocal follows the GraphQL execution across parallel resolvers. Child tasks may outlive the operation.
internal sealed class OperationDiagnostics : IDisposable
{
    private static readonly AsyncLocal<OperationDiagnostics?> Slot = new();
    private readonly OperationDiagnostics? _parent = Current;
    private readonly long _start = Stopwatch.GetTimestamp();
    private int _closed, _find, _aggregate, _getMore, _otherReads, _writes, _batches, _untracked;
    private int _saves, _failedSaves, _commits, _aborts;
    private long _saveTicks;
    private string _scope = "none";

    internal static OperationDiagnostics? Current => Slot.Value is { _closed: 0 } current ? current : null;

    internal OperationDiagnostics() => Slot.Value = this;

    internal void CommandStarted(string command)
    {
        switch (command)
        {
            case "find": Interlocked.Increment(ref _find); break;
            case "aggregate": Interlocked.Increment(ref _aggregate); break;
            case "getMore": Interlocked.Increment(ref _getMore); break;
            case "count" or "distinct": Interlocked.Increment(ref _otherReads); break;
            case "insert" or "update" or "delete" or "findAndModify" or "bulkWrite":
                Interlocked.Increment(ref _writes);
                break;
        }
    }

    internal void CommandSucceeded(string command)
    {
        if (command == "commitTransaction") Interlocked.Increment(ref _commits);
        if (command == "abortTransaction") Interlocked.Increment(ref _aborts);
    }

    internal void BatchPlanApplied() => Interlocked.Increment(ref _batches);
    internal void TrackingDisabled() => Interlocked.Exchange(ref _untracked, 1);
    internal void TransactionScope(string state) => _scope = state;

    internal void Saved(long start, bool succeeded)
    {
        Interlocked.Add(ref _saveTicks, Stopwatch.GetElapsedTime(start).Ticks);
        if (succeeded) Interlocked.Increment(ref _saves);
        else Interlocked.Increment(ref _failedSaves);
    }

    internal object Snapshot(string operation, string kind, bool hasErrors) => new
    {
        operation, kind, traceId = Activity.Current?.TraceId.ToString(), hasErrors,
        elapsedMs = Stopwatch.GetElapsedTime(_start).TotalMilliseconds,
        query = new
        {
            find = _find, aggregate = _aggregate, getMore = _getMore, otherReads = _otherReads,
            batchPlans = _batches, trackingDisabled = _untracked != 0
        },
        unitOfWork = new
        {
            saves = _saves, failedSaves = _failedSaves, saveMs = TimeSpan.FromTicks(_saveTicks).TotalMilliseconds,
            scope = _scope, writeCommands = _writes, commits = _commits, aborts = _aborts
        }
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) Slot.Value = _parent;
    }
}
