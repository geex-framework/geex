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
