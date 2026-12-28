using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class MessageReceiptApiTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Fact]
    public async Task MessageContentRoundTripsWithAndWithoutAStructuredBody()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var plain = work.Attach(new Message("通知", MessageSeverityType.Info));
        var todo = work.Attach(new Message("待办", new ToDoContent(null!, "source") { _ = "正文", Detail = "详情" }));
        await work.SaveChanges();

        using var verify = RootService.CreateScope();
        var stored = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>();
        Assert.Null(stored.Single(x => x.Id == plain.Id).Content);
        var body = Assert.IsType<ToDoContent>(stored.Single(x => x.Id == todo.Id).Content);
        Assert.Equal("正文", body._);
        Assert.Equal("详情", body.Detail);
        Assert.Equal("source", body.Meta);
    }

    [Fact]
    public async Task InboxPreservesContentAcrossReadAndKeepsDeliveriesPrivate()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var name = "inbox_" + ObjectId.GenerateNewId();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        var peer = work.Create(new CreateUserRequest { Username = name + "_peer", Password = "Local-test-1" });
        var message = work.Attach(new Message("邀请", new InteractContent { _ = "仅收件人可见" }));
        await message.DistributeAsync(recipient.Id);
        await work.SaveChanges();
        const string query = """
            query {
              unreadMessages(take: 10) { items { id content { _ } createdOn receipt { id generation } } }
              readMessages(take: 10) { items { id content { _ } createdOn } }
            }
            """;
        using var client = UserClient(name);
        var (before, _) = await client.PostGqlRequest(query);
        var unread = Assert.Single(before["data"]!["unreadMessages"]!["items"]!.AsArray())!;
        Assert.Equal(message.Id, (string?)unread["id"]);
        Assert.Equal("仅收件人可见", (string?)unread["content"]!["_"]);
        var (marked, _) = await client.PostGqlRequest("""
            mutation($request: MarkMessagesReadRequest!) { markMessagesRead(request: $request) }
            """, new { request = new { userId = recipient.Id, receipts = new[] { unread["receipt"] } } });
        Assert.True(marked["data"]!["markMessagesRead"]!.GetValue<bool>());
        var (after, _) = await client.PostGqlRequest(query);
        Assert.Empty(after["data"]!["unreadMessages"]!["items"]!.AsArray());
        var read = Assert.Single(after["data"]!["readMessages"]!["items"]!.AsArray())!;
        Assert.Equal(message.Id, (string?)read["id"]);
        Assert.True(JsonNode.DeepEquals(unread["content"], read["content"]));
        Assert.True(JsonNode.DeepEquals(unread["createdOn"], read["createdOn"]));

        using var other = UserClient(peer.Username);
        var (foreign, _) = await other.PostGqlRequest(query);
        Assert.Empty(foreign["data"]!["readMessages"]!["items"]!.AsArray());
        Assert.Empty(foreign["data"]!["unreadMessages"]!["items"]!.AsArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchReadRejectsStaleOrForeignReceiptsAndCanBeRetriedFromTheInbox(bool foreignReceipt)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var name = "inbox_" + ObjectId.GenerateNewId();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        var other = work.Create(new CreateUserRequest { Username = name + "_other", Password = "Local-test-1" });
        var first = work.Attach(new Message("First", MessageSeverityType.Info));
        var second = work.Attach(new Message("Second", MessageSeverityType.Info));
        var unselected = work.Attach(new Message("Unselected", MessageSeverityType.Info));
        await first.DistributeAsync(recipient.Id);
        await second.DistributeAsync(recipient.Id, other.Id);
        await unselected.DistributeAsync(recipient.Id);
        await work.SaveChanges();

        using var client = UserClient(name);
        using var peer = UserClient(other.Username);
        var original = await Inbox(client);
        var peerInbox = await Inbox(peer);
        var invalid = foreignReceipt ? peerInbox.Unread[second.Id] : original.Unread[second.Id];
        if (!foreignReceipt)
        {
            await second.DistributeAsync(recipient.Id);
            await work.SaveChanges();
        }

        var rejected = await Mark(original.Unread[first.Id], invalid);
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.Equal("SelectionChanged", (string?)error["extensions"]!["reason"]);
        var refreshed = await Inbox(client);
        Assert.Empty(refreshed.Read);
        Assert.Equal(3, refreshed.Unread.Count);
        Assert.True(JsonNode.DeepEquals(original.Unread[first.Id], refreshed.Unread[first.Id]));
        Assert.False(JsonNode.DeepEquals(invalid, refreshed.Unread[second.Id]));

        var attempts = new List<object>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var saved = await Mark(refreshed.Unread[first.Id], refreshed.Unread[second.Id]);
            Assert.Null(saved["errors"]);
            Assert.True(saved["data"]!["markMessagesRead"]!.GetValue<bool>());
            var after = await Inbox(client);
            Assert.Equal(unselected.Id, Assert.Single(after.Unread).Key);
            Assert.Equal(2, after.Read.Count);
            foreach (var id in new[] { first.Id, second.Id })
                Assert.True(JsonNode.DeepEquals(refreshed.Unread[id], after.Read[id]));
            attempts.Add(new { after.Read, after.Unread });
        }
        var peerAfter = await Inbox(peer);
        Assert.Empty(peerAfter.Read);
        Assert.True(JsonNode.DeepEquals(peerInbox.Unread[second.Id], peerAfter.Unread[second.Id]));
        await TestExtensions.WriteBusinessEvidence(nameof(BatchReadRejectsStaleOrForeignReceiptsAndCanBeRetriedFromTheInbox),
            new
            {
                foreignReceipt, selected = new[] { original.Unread[first.Id], invalid },
                rejected = error["extensions"]!["reason"], refreshed.Unread, attempts, peerUnread = peerAfter.Unread
            });

        async Task<JsonNode> Mark(params JsonNode[] receipts)
        {
            var (result, _) = await client.PostGqlRequest("""
                mutation($request: MarkMessagesReadRequest!) { markMessagesRead(request: $request) }
                """, new { request = new { userId = recipient.Id, receipts } }, ignoreError: true);
            return result;
        }
    }

    private static async Task<(Dictionary<string, JsonNode> Unread, Dictionary<string, JsonNode> Read)> Inbox(HttpClient client)
    {
        var (result, _) = await client.PostGqlRequest("""
            query {
              unreadMessages(take: 10) { items { id receipt { id generation } } }
              readMessages(take: 10) { items { id receipt { id generation } } }
            }
            """);
        Assert.Null(result["errors"]);
        Dictionary<string, JsonNode> Receipts(string field) => result["data"]![field]!["items"]!.AsArray()
            .ToDictionary(row => row!["id"]!.GetValue<string>(), row => row!["receipt"]!);
        return (Receipts("unreadMessages"), Receipts("readMessages"));
    }
}
