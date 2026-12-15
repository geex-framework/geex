using System.Diagnostics;
using System.Text.Json;
using Geex.Storage;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public class OperationDiagnosticsTests
{
    [Fact]
    public async Task ParallelResolversShareCountsButNestedOperationsAreIsolated()
    {
        OperationDiagnostics.Current.ShouldBeNull();
        using (var outer = new OperationDiagnostics())
        {
            await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(async () =>
            {
                OperationDiagnostics.Current!.CommandStarted("find");
                using (var child = new OperationDiagnostics())
                {
                    await Task.Yield();
                    OperationDiagnostics.Current!.CommandStarted("aggregate");
                    Read(child, "query").GetProperty("aggregate").GetInt32().ShouldBe(1);
                }
                OperationDiagnostics.Current.ShouldBeSameAs(outer);
            })));
            Read(outer, "query").GetProperty("find").GetInt32().ShouldBe(32);
            Read(outer, "query").GetProperty("aggregate").GetInt32().ShouldBe(0);
        }
        OperationDiagnostics.Current.ShouldBeNull();
    }

    [Fact]
    public async Task BackgroundTasksDoNotInheritAFinishedOperation()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = new OperationDiagnostics();
        var pending = Task.Run(async () =>
        {
            await signal.Task;
            return OperationDiagnostics.Current;
        });
        operation.Dispose();
        signal.SetResult();
        (await pending).ShouldBeNull();
    }

    [Fact]
    public void SavesAndSuccessfulDatabaseTransactionsHaveSeparateOutcomes()
    {
        using var trace = new OperationDiagnostics();
        trace.Saved(Stopwatch.GetTimestamp(), true);
        trace.Saved(Stopwatch.GetTimestamp(), false);
        trace.CommandStarted("commitTransaction");
        trace.CommandSucceeded("abortTransaction");
        trace.CommandStarted("sensitive-unknown-command");
        var work = Read(trace, "unitOfWork");
        work.GetProperty("saves").GetInt32().ShouldBe(1);
        work.GetProperty("failedSaves").GetInt32().ShouldBe(1);
        work.GetProperty("commits").GetInt32().ShouldBe(0);
        work.GetProperty("aborts").GetInt32().ShouldBe(1);
        JsonSerializer.Serialize(trace.Snapshot("Update", "Mutation", true)).ShouldNotContain("sensitive");
    }

    private static JsonElement Read(OperationDiagnostics trace, string section)
        => JsonSerializer.SerializeToElement(trace.Snapshot("Read", "Query", false)).GetProperty(section);
}
