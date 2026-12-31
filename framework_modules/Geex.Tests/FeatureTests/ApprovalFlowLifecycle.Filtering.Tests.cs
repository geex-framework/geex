namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData("canEdit")]
    [InlineData("canEditForm")]
    public async Task EditingFilterUsesTheViewingUserAndWorksWithoutSelectingNodes(string field)
    {
        var flow = await CreateFlow();
        using var creator = UserClient(flow.Creator);
        using var approver = UserClient(flow.Approver);
        var query = $$"""
            query($id: String!, $allowed: Boolean!) {
              approvalFlow(filter: { id: { eq: $id }, {{field}}: { eq: $allowed } }) {
                totalCount
                items { id }
              }
            }
            """;

        foreach (var (client, expected) in new[] { (creator, true), (approver, false) })
        {
            var result = await Execute(client, query, new { id = flow.FlowId, allowed = expected });
            Assert.Null(result["errors"]);
            var page = result["data"]!["approvalFlow"]!;
            Assert.Equal(1, page["totalCount"]!.GetValue<int>());
            Assert.Equal(flow.FlowId, Assert.Single(page["items"]!.AsArray())!["id"]!.GetValue<string>());

            var excluded = await Execute(client, query, new { id = flow.FlowId, allowed = !expected });
            Assert.Null(excluded["errors"]);
            Assert.Equal(0, excluded["data"]!["approvalFlow"]!["totalCount"]!.GetValue<int>());
        }
    }
}
