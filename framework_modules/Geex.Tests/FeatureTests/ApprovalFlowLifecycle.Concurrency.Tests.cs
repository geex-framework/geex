using System.Net;
using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_one_of_a_draft_save_and_a_concurrent_withdrawal_can_commit(bool saveWins)
    {
        var setup = await CreateFlow(withDraft: true, nodeCount: 2);
        using var first = UserClient(setup.Approver);
        using var second = UserClient(setup.Creator);
        var approval = await Execute(first, ApproveNode, new
        {
            request = new { nodeId = setup.NodeId, revision = await ReadFlowRevision(first, setup.FlowId), message = "ok" }
        }, HttpStatusCode.OK);
        Assert.Null(approval["errors"]);
        var revision = await ReadFlowRevision(first, setup.FlowId);
        var original = await ScopedService.GetRequiredService<IUnitOfWork>().DbContext.Collection<ApprovalFlowNode>()
            .Find(x => x.ApprovalFlowId == setup.FlowId).SortBy(x => x.Index).ToListAsync();
        var next = original[1].Id;
        Task<JsonNode> Submit(bool save, HttpStatusCode expected) => save
            ? Execute(second, """
                mutation($nodeId: String!, $revision: String!) {
                  saveApprovalFlowNodeForm(nodeId: $nodeId, revision: $revision, values: [{key: "reason", values: ["Draft B"]}]) { id }
                }
                """, new { nodeId = next, revision }, expected)
            : Execute(first, """
                mutation($nodeId: String!, $revision: String!) { withdrawApprovalFlowNode(nodeId: $nodeId, revision: $revision) { id } }
                """, new { nodeId = setup.NodeId, revision }, expected);

        // 先发的操作已通过业务校验, 在持久化前让另一请求提交同一版本.
        var ready = new TaskCompletionSource<(string Revision, int Index, bool Viewed)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(15);
        JsonNode conflict;
        string committed;
        using (WithCompetingWrite(async context =>
        {
            if (ready.Task.IsCompleted || context.MemoryDataCache.Get<ApprovalFlow>(setup.FlowId) is not { } flow) return;
            var viewed = context.MemoryDataCache.Get<ApprovalFlowNode>(next)?.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed) == true;
            if (ready.TrySetResult((flow.Revision, flow.ActiveIndex, viewed)))
                await resume.Task.WaitAsync(timeout);
        }))
        {
            var pending = Submit(!saveWins, HttpStatusCode.Conflict);
            try
            {
                var staged = await ready.Task.WaitAsync(timeout);
                Assert.Equal(revision, staged.Revision);
                Assert.Equal(saveWins ? 0 : 1, staged.Index);
                Assert.Equal(!saveWins, staged.Viewed);
                Assert.Null((await Submit(saveWins, HttpStatusCode.OK))["errors"]);
                committed = await ReadFlowRevision(first, setup.FlowId);
                Assert.NotEqual(revision, committed);
            }
            finally
            {
                resume.TrySetResult();
                conflict = await pending;
            }
        }
        Assert.Null(conflict["data"]);
        Assert.Equal("Conflict", Assert.Single(conflict["errors"]!.AsArray())!["extensions"]!["code"]!.GetValue<string>());

        using var read = RootService.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var saved = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        var nodes = await db.Collection<ApprovalFlowNode>().Find(x => x.ApprovalFlowId == setup.FlowId).SortBy(x => x.Index).ToListAsync();
        var logs = await db.Collection<ApprovalFlowNodeLog>()
            .Find(x => x.ApprovalFlowNodeId == next || x.ApprovalFlowNodeId == setup.NodeId).ToListAsync();
        var views = logs.Count(x => x.ApprovalFlowNodeId == next && x.LogType == ApprovalFlowNodeLogType.View);
        var edits = logs.Count(x => x.ApprovalFlowNodeId == next && x.LogType == ApprovalFlowNodeLogType.Edit);
        var withdrawals = logs.Count(x => x.ApprovalFlowNodeId == setup.NodeId && x.LogType == ApprovalFlowNodeLogType.Withdraw);
        var notices = await db.Collection<Message>().Find(x => x.Title.Contains(setup.Approver) && x.Title.Contains("撤回")).ToListAsync();
        await TestExtensions.WriteBusinessEvidence(nameof(Only_one_of_a_draft_save_and_a_concurrent_withdrawal_can_commit),
            new { saveWins, setup.FlowId, setup.NodeId, next, originalRevision = revision, committed, persistedRevision = saved.Revision, saved.ActiveIndex,
                nodes[0].ApprovalTime, nodes[1].FormValues, views, edits, withdrawals, notices = notices.Count });
        Assert.Equal(committed, saved.Revision);
        Assert.Equal(saveWins ? 1 : 0, saved.ActiveIndex);
        Assert.Equal(saveWins, nodes[0].NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved));
        Assert.Equal(saveWins ? original[0].ApprovalTime : null, nodes[0].ApprovalTime);
        Assert.Equal(saveWins, nodes[1].NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        Assert.Equal(saveWins ? 1 : 0, views);
        Assert.Equal(views, edits);
        Assert.Equal(saveWins ? 0 : 1, withdrawals);
        Assert.Equal(withdrawals, notices.Count);
        Assert.All(notices, notice => Assert.Equal(setup.FlowId, notice.Meta?["ApprovalFlowId"]?.GetValue<string>()));
        var changed = saveWins ? 1 : 0;
        Assert.NotEqual(original[changed].Revision, nodes[changed].Revision);
        Assert.Equal(original[1 - changed].Revision, nodes[1 - changed].Revision);
        if (saveWins) Assert.Equal("Draft B", Assert.Single(Assert.Single(nodes[1].FormValues).Values));
        else Assert.Empty(nodes[1].FormValues);
    }
}
