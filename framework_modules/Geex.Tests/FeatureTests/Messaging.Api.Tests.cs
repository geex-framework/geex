using Geex.Extensions.Identity.Core.Entities;
using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Messaging.Gql;
using Geex.MultiTenant;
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

    [Theory]
    [InlineData("read")]
    [InlineData("withdraw")]
    [InlineData("delete")]
    [InlineData("edit")]
    [InlineData("send")]
    [InlineData("list")]
    public async Task InboxParticipantCannotManageTheOtherRecipientsOrMessage(string operation)
    {
        var name = "inbox" + ObjectId.GenerateNewId();
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        var other = work.Create(new CreateUserRequest { Username = name + "b", Password = "Local-test-2" });
        var message = work.Attach(new Message("正文", MessageSeverityType.Info));
        await message.DistributeAsync(recipient.Id, other.Id);
        await work.SaveChanges();

        using var client = UserClient(name);
        var query = operation switch
        {
            "read" => "mutation { markMessagesRead(request: { messageIds: [\"MESSAGE\"], userId: \"OTHER\" }) }",
            "withdraw" => "mutation { deleteMessageDistributions(request: { messageId: \"MESSAGE\", userIds: [\"OTHER\"] }) }",
            "delete" => "mutation { deleteMessage(request: { messageId: \"MESSAGE\" }) }",
            "edit" => "mutation { editMessage(request: { id: \"MESSAGE\", text: \"错误内容\" }) }",
            "send" => "mutation { sendMessage(request: { messageId: \"MESSAGE\", toUserIds: [\"OTHER\"] }) }",
            _ => "query { messages(filter: { id: { eq: \"MESSAGE\" } }) { totalCount } }"
        };
        var (result, _) = await client.PostGqlRequest(query.Replace("MESSAGE", message.Id).Replace("OTHER", other.Id),
            new { }, ignoreError: true);
        if (operation == "list") result["data"]!["messages"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
        else result["errors"].ShouldNotBeNull();

        await client.PostGqlRequest("""
            mutation($id: String!, $user: String!) { markMessagesRead(request: { messageIds: [$id], userId: $user }) }
            """, new { id = message.Id, user = recipient.Id });

        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<Message>().Single(x => x.Id == message.Id).Title.ShouldBe("正文");
        var links = saved.Query<MessageDistribution>().Where(x => x.MessageId == message.Id).ToList();
        links.Count.ShouldBe(2);
        links.Single(x => x.ToUserId == recipient.Id).IsRead.ShouldBeTrue();
        links.Single(x => x.ToUserId == other.Id).IsRead.ShouldBeFalse();
    }

    [Fact]
    public async Task MessageOwnershipAndRecipientIdsNeverExpandTheTenantScope()
    {
        var tenant = "legacy" + ObjectId.GenerateNewId();
        using var setup = RootService.CreateScope();
        using var current = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var manager = work.Create(new CreateUserRequest { Username = tenant, Password = "Local-test-1" });
        await work.SaveChanges();
        using var actor = setup.ServiceProvider.GetRequiredService<ICurrentUser>().Change(manager.Id);
        var authored = await work.Request(new CreateMessageRequest { Text = "本租户本人消息", Severity = MessageSeverityType.Info });
        var local = work.Attach(new Message("当前租户", MessageSeverityType.Info));
        await work.SaveChanges();
        string hostId;
        using (var host = RootService.CreateScope())
        using (host.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(""))
        using (host.ServiceProvider.GetRequiredService<ICurrentUser>().Change(manager.Id))
        {
            var outside = host.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var message = (Message)await outside.Request(new CreateMessageRequest { Text = "宿主消息", Severity = MessageSeverityType.Info });
            await message.DistributeAsync(manager.Id);
            await outside.SaveChanges();
            hostId = message.Id;
        }

        async Task<List<string>> Visible()
        {
            using var read = RootService.CreateScope();
            using var scope = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            using var user = read.ServiceProvider.GetRequiredService<ICurrentUser>().Change(manager.Id);
            var messages = new MessageQuery(read.ServiceProvider.GetRequiredService<IUnitOfWork>());
            return (await messages.Messages()).Select(x => x.Id).ToList();
        }
        (await Visible()).ShouldBe([authored.Id]);
        var inbox = new MessageQuery(work);
        (await inbox.UnreadMessages()).Any(x => x.Id == hostId).ShouldBeFalse();
        await work.Request(new MarkMessagesReadRequest { UserId = manager.Id, MessageIds = [hostId] });
        await work.Request(new DeleteMessageDistributionsRequest { MessageId = hostId, UserIds = [manager.Id] });
        await work.SaveChanges();
        await work.Request(new AuthorizeRequest
        {
            AuthorizeTargetType = AuthorizeTargetType.User,
            Target = manager.Id,
            AllowedPermissions = [MessagingPermission.Manage]
        });
        await work.SaveChanges();
        var visible = await Visible();
        visible.ShouldContain(local.Id);
        visible.ShouldContain(authored.Id);
        visible.ShouldNotContain(hostId);
        using var check = RootService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MessageDistribution>()
            .Single(x => x.MessageId == hostId).IsRead.ShouldBeFalse();
    }

    [Fact]
    public async Task ManagementGrantExtendsMessageAccessOnlyWithinTheCurrentScope()
    {
        var username = "manager" + ObjectId.GenerateNewId();
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var manager = work.Create(new CreateUserRequest { Username = username, Password = "Local-test-1" });
        var local = work.Attach(new Message("宿主消息", MessageSeverityType.Info));
        var tenant = "tenant" + username;
        Message foreign;
        using (setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
            foreign = work.Attach(new Message("其他租户", MessageSeverityType.Info));
        await work.SaveChanges();
        using var client = UserClient(username);
        const string query = "query($id: String!) { messages(filter: { id: { eq: $id } }) { totalCount } }";
        const string edit = "mutation($id: String!) { editMessage(request: { id: $id, text: \"管理员修订\" }) }";
        async Task<int> Count(string id)
        {
            var (result, _) = await client.PostGqlRequest(query, new { id });
            return result["data"]!["messages"]!["totalCount"]!.GetValue<int>();
        }

        (await Count(local.Id)).ShouldBe(0);
        using var admin = SuperAdminClient;
        await admin.PostGqlRequest(
            "mutation($request: AuthorizeRequest!) { authorize(request: $request) }",
            new { request = new { target = manager.Id, authorizeTargetType = "User", allowedPermissions = new[] { "messaging_admin_manageMessages" } } });
        (await Count(local.Id)).ShouldBe(1);
        (await Count(foreign.Id)).ShouldBe(0);
        await client.PostGqlRequest(edit, new { id = local.Id });
        var (denied, _) = await client.PostGqlRequest(edit, new { id = foreign.Id }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        var (all, _) = await admin.PostGqlRequest(query, new { id = foreign.Id });
        all["data"]!["messages"]!["totalCount"]!.GetValue<int>().ShouldBe(0);

        using var read = RootService.CreateScope();
        var messages = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>();
        messages.Single(message => message.Id == local.Id).Title.ShouldBe("管理员修订");
        messages.Any(message => message.Id == foreign.Id).ShouldBeFalse();
        using var current = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>()
            .Single(message => message.Id == foreign.Id).Title.ShouldBe("其他租户");
    }

    [Fact]
    public async Task MessageEditorRejectsUnknownTargetsAndBlankTitles()
    {
        using var admin = SuperAdminClient;
        var (missing, _) = await admin.PostGqlRequest("mutation($id: String!) { editMessage(request: { id: $id }) }",
            new { id = ObjectId.GenerateNewId().ToString() }, ignoreError: true);
        missing["errors"].ShouldNotBeNull();
        var (blank, _) = await admin.PostGqlRequest("mutation { createMessage(request: { text: \"  \" }) { id } }",
            new { }, ignoreError: true);
        blank["errors"].ShouldNotBeNull();
    }

    [Fact]
    public async Task CreatorCanDeleteOwnUnsentMessage()
    {
        var username = "editor" + ObjectId.GenerateNewId();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var author = work.Create(new CreateUserRequest
        {
            Username = username, Nickname = username, Password = "Local-test-1"
        });
        var other = work.Create(new CreateUserRequest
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EntityDeletionRemovesOnlyItsOwnSavedAndPendingDeliveries(bool persisted)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var target = work.Attach(new Message("Target", MessageSeverityType.Info));
        var other = work.Attach(new Message("Other", MessageSeverityType.Info));
        var recipient = ObjectId.GenerateNewId().ToString();
        await target.DistributeAsync(recipient);
        await other.DistributeAsync(recipient);
        if (persisted) await work.SaveChanges();
        await target.DistributeAsync(ObjectId.GenerateNewId().ToString());
        await target.DeleteAsync();
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<Message>().Any(x => x.Id == target.Id).ShouldBeFalse();
        saved.Query<MessageDistribution>().Any(x => x.MessageId == target.Id).ShouldBeFalse();
        saved.Query<MessageDistribution>().Single(x => x.MessageId == other.Id).ToUserId.ShouldBe(recipient);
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
    public async Task ConcurrentFirstDeliverySharesOneDistribution()
    {
        var recipient = ObjectId.GenerateNewId().ToString();
        using var seed = RootService.CreateScope();
        var setup = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var message = await setup.Request(new CreateMessageRequest { Text = "concurrent delivery" });
        await setup.SaveChanges();
        using var a = RootService.CreateScope();
        using var b = RootService.CreateScope();
        var first = a.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var second = b.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var send = new SendNotificationMessageRequest { MessageId = message.Id, ToUserIds = [recipient] };
        await first.Request(send);
        await second.Request(send);
        await first.SaveChanges();
        first.Query<MessageDistribution>().Single(x => x.MessageId == message.Id).IsRead = true;
        await first.SaveChanges();
        await second.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var delivered = saved.Query<MessageDistribution>().Single(x => x.MessageId == message.Id);
        delivered.ToUserId.ShouldBe(recipient);
        delivered.IsRead.ShouldBeTrue();
        await saved.Request(send);
        await saved.SaveChanges();
        saved.Query<MessageDistribution>().Count(x => x.MessageId == message.Id).ShouldBe(1);
        delivered.IsRead.ShouldBeFalse();

        using var race = RootService.CreateScope();
        var competing = race.ServiceProvider.GetRequiredService<IUnitOfWork>();
        competing.Attach(new MessageDistribution(message.Id, recipient));
        var duplicate = await Should.ThrowAsync<global::MongoDB.Driver.MongoBulkWriteException<MessageDistribution>>(
            () => competing.SaveChanges());
        duplicate.WriteErrors.Single().Category.ShouldBe(global::MongoDB.Driver.ServerErrorCategory.DuplicateKey);
    }

    [Fact]
    public async Task DeliveryCannotCommitAfterTheMessageWasDeleted()
    {
        using var seed = RootService.CreateScope();
        var writer = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var message = writer.Attach(new Message("Deleted before first delivery", MessageSeverityType.Info));
        await writer.SaveChanges();
        using var send = RootService.CreateScope();
        var sender = send.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await sender.Request(new SendNotificationMessageRequest { MessageId = message.Id, ToUserIds = [GeexConstants.SuperAdminId] });
        await message.DeleteAsync();
        await writer.SaveChanges();
        await Should.ThrowAsync<global::MongoDB.Entities.Exceptions.RevisionConflictException>(() => sender.SaveChanges());

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<MessageDistribution>().Any(x => x.MessageId == message.Id).ShouldBeFalse();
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
