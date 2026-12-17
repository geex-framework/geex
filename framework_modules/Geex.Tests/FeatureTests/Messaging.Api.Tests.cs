using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Core.Sms;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class MessagingApiTests : TestsBase
{
    public MessagingApiTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task RevokeDistributionOnlyRemovesSelectedRecipientsOfTheTargetMessage()
    {
        var first = GeexConstants.SuperAdminId;
        var second = ObjectId.GenerateNewId().ToString();
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        var target = uow.Attach(new Message("Target", MessageSeverityType.Info));
        var other = uow.Attach(new Message("Other", MessageSeverityType.Info));
        await target.DistributeAsync(first, second);
        await other.DistributeAsync(first, second);
        await uow.SaveChanges();
        using var admin = SuperAdminClient;
        var (_, read) = await admin.PostGqlRequest("""
            mutation($id: String!, $user: String!) {
                markMessagesRead(request: { messageIds: [$id], userId: $user })
            }
            """, new { id = other.Id, user = first });
        read.ShouldNotContain("errors");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (data, response) = await admin.PostGqlRequest("""
                mutation($id: String!, $user: String!) {
                    deleteMessageDistributions(request: { messageId: $id, userIds: [$user] })
                }
                """, new { id = target.Id, user = first });
            response.ShouldNotContain("errors");
            data["data"]!["deleteMessageDistributions"]!.GetValue<bool>().ShouldBeTrue();
        }

        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var links = saved.Query<MessageDistribution>().Where(d => d.MessageId == target.Id || d.MessageId == other.Id).ToList();
        links.Count.ShouldBe(3);
        links.Single(d => d.MessageId == target.Id).ToUserId.ShouldBe(second);
        links.Single(d => d.MessageId == other.Id && d.ToUserId == first).IsRead.ShouldBeTrue();
        links.Single(d => d.MessageId == other.Id && d.ToUserId == second).IsRead.ShouldBeFalse();
        saved.Query<Message>().Any(m => m.Id == target.Id).ShouldBeTrue();
    }

    [Fact]
    public async Task SendSmsVirtualShouldWork()
    {
        VirtualSmsStore.Sent.Clear();
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var result = await uow.Request(new SendSmsRequest("13800138000", ["1234"]));
        result.ShouldBeTrue();
        VirtualSmsStore.Sent.Any(x => x.Phone == "13800138000").ShouldBeTrue();
    }

    [Fact]
    public async Task MessageMetaShouldBeQueryable()
    {
        string messageId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var message = await uow.Request(new CreateMessageRequest
            {
                Text = "meta field",
                Severity = MessageSeverityType.Info,
                Meta = JsonNode.Parse("""{"ApprovalFlowId":"flow-1"}"""),
            });
            await uow.SaveChanges();
            messageId = message.Id;
            messageId.ShouldNotBeNull();
        }

        var client = SuperAdminClient;
        var query = """
            query {
                messages(take: 50) {
                    items { id title meta }
                }
            }
            """;
        var (responseData, responseString) = await client.PostGqlRequest(query);
        responseString.ShouldNotContain("errors");
        var items = responseData["data"]["messages"]["items"]!.AsArray();
        var created = items.First(x => x!["id"]!.GetValue<string>() == messageId);
        created!["title"]!.GetValue<string>().ShouldBe("meta field");
        created["meta"]!["ApprovalFlowId"]!.GetValue<string>().ShouldBe("flow-1");
        await TestExtensions.WriteBusinessEvidence(nameof(MessageMetaShouldBeQueryable), new
        {
            endpoint = "/graphql", request = new { query }, response = responseData, messageId
        });
    }

    [Fact]
    public async Task QueryUnreadMessagesShouldWork()
    {
        var client = SuperAdminClient;
        var query = """
            query {
                unreadMessages(take: 10) {
                    items { id title }
                    totalCount
                }
            }
            """;
        var (responseData, responseString) = await client.PostGqlRequest(query);
        responseString.ShouldNotContain("errors");
        responseData["data"]["unreadMessages"]["totalCount"].GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task CreatorCanDeleteOwnUnsentMessage()
    {
        var username = "editor" + ObjectId.GenerateNewId();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var author = await work.Request(new CreateUserRequest
        {
            Username = username, Nickname = username, Password = "Local-test-1"
        });
        var other = await work.Request(new CreateUserRequest
        {
            Username = username + "b", Nickname = username + "b", Password = "Local-test-2"
        });
        await work.SaveChanges();

        using var client = UserClient(username);
        var (created, _) = await client.PostGqlRequest("""
            mutation { createMessage(request: { text: "Draft" }) { id fromUserId } }
            """, new { });
        var message = created["data"]!["createMessage"]!;
        var id = message["id"]!.GetValue<string>();
        const string delete = "mutation($id: String!) { deleteMessage(request: { messageId: $id }) }";
        using var stranger = UserClient(other.Username);
        var (denied, _) = await stranger.PostGqlRequest(delete, new { id }, ignoreError: true);
        var (result, _) = await client.PostGqlRequest(delete, new { id }, ignoreError: true);
        using var check = RootService.CreateScope();
        var exists = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>().Any(x => x.Id == id);
        await TestExtensions.WriteBusinessEvidence(nameof(CreatorCanDeleteOwnUnsentMessage),
            new { author.Id, created, denied = denied["errors"] != null, result, exists });
        message["fromUserId"].ShouldNotBeNull().GetValue<string>().ShouldBe(author.Id);
        denied["errors"].ShouldNotBeNull();
        result["errors"].ShouldBeNull();
        result["data"]!["deleteMessage"]!.GetValue<bool>().ShouldBeTrue();
        exists.ShouldBeFalse();
    }

    [Fact]
    public async Task DeleteMessageShouldWork()
    {
        string messageId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var message = (Message)await uow.Request(new CreateMessageRequest { Text = "delete me" });
            await message.DistributeAsync(GeexConstants.SuperAdminId, ObjectId.GenerateNewId().ToString());
            await uow.SaveChanges();
            messageId = message.Id;
            messageId.ShouldNotBeNull();
        }

        var client = SuperAdminClient;
        var mutation = """
            mutation($id: String!) {
                deleteMessage(request: { messageId: $id })
            }
            """;
        var (responseData, responseString) = await client.PostGqlRequest(mutation, new { id = messageId });
        responseString.ShouldNotContain("errors");
        ((bool)responseData["data"]!["deleteMessage"]!).ShouldBeTrue();
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<Message>().Any(m => m.Id == messageId).ShouldBeFalse();
        saved.Query<MessageDistribution>().Any(d => d.MessageId == messageId).ShouldBeFalse();
    }

    [Fact]
    public async Task RedistributeSameMessageShouldRemarkUnread()
    {
        const string toUserId = "redistribute-user";
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var message = (Message)await uow.Request(new CreateMessageRequest { Text = "redistribute me" });
        await message.DistributeAsync(toUserId);
        await uow.SaveChanges();

        var distribution = uow.Query<MessageDistribution>()
            .First(x => x.MessageId == message.Id && x.ToUserId == toUserId);
        distribution.IsRead.ShouldBeFalse();

        distribution.IsRead = true;
        await uow.SaveChanges();

        await message.DistributeAsync(toUserId);
        await uow.SaveChanges();

        var redistributed = uow.Query<MessageDistribution>()
            .Where(x => x.MessageId == message.Id && x.ToUserId == toUserId)
            .ToList();
        redistributed.Count.ShouldBe(1);
        redistributed[0].IsRead.ShouldBeFalse();
        await TestExtensions.WriteBusinessEvidence(nameof(RedistributeSameMessageShouldRemarkUnread), new
        {
            messageId = message.Id, toUserId,
            distributions = redistributed.Select(x => new { x.Id, x.MessageId, x.ToUserId, x.IsRead }).ToArray()
        });
    }
}
