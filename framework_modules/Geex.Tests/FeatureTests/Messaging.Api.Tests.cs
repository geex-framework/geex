using Autofac;
using Geex.Extensions.Identity.Core.Entities;
using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Messaging.Gql;
using Geex.MultiTenant;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Storage;
using System.Net.Http.Json;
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

    private const string ManualSend = """
        mutation($request: SendNotificationMessageRequest!) {
          sendMessage(request: $request)
        }
        """;

    [Fact]
    public async Task ManualSendUsesTheReviewedMessageWithoutQueryingItAgain()
    {
        var seed = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = seed.Attach(new Message("Single body read", MessageSeverityType.Info));
        await seed.SaveChanges();

        using var scope = ObserveQueries(out var queries);
        using var actor = scope.Resolve<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var work = scope.Resolve<IUnitOfWork>();
        var request = new SendNotificationMessageRequest
        {
            MessageId = message.Id, Revision = message.Revision, ToUserIds = [GeexConstants.SuperAdminId]
        };
        Assert.True(await new MessageMutation(work).SendMessage(request));
        Assert.Single(queries, q => q.Entity == typeof(Message));
        await work.SaveChanges();

        using var check = RootService.CreateScope();
        var copy = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MessageDistribution>()
            .Single(row => row.MessageId == message.Id);
        Assert.Equal(GeexConstants.SuperAdminId, copy.ToUserId);
    }

    [Fact]
    public async Task ManagerWithdrawalReadsTheMessageOnceInsideTheTransaction()
    {
        var seed = ScopedService.GetRequiredService<IUnitOfWork>();
        var recipient = ObjectId.GenerateNewId().ToString();
        var message = seed.Attach(new Message("Manager withdrawal", MessageSeverityType.Info));
        await message.DistributeAsync(recipient);
        await seed.SaveChanges();

        using var scope = ObserveQueries(out var queries);
        using var actor = scope.Resolve<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var work = scope.Resolve<IUnitOfWork>();
        var request = new DeleteMessageDistributionsRequest
        {
            MessageId = message.Id, Revision = message.Revision, UserIds = [recipient, recipient]
        };
        Assert.True(await new MessageMutation(work).DeleteMessageDistributions(request));
        Assert.True(Assert.Single(queries, q => q.Entity == typeof(Message)).InTransaction);
        await work.SaveChanges();

        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Assert.False(saved.Query<MessageDistribution>().Any(row => row.MessageId == message.Id));
        Assert.NotEqual(request.Revision, saved.Query<Message>().Single(row => row.Id == message.Id).Revision);
    }

    [Theory]
    [InlineData(false)]
    public async Task ManualSendRejectsUnavailableRecipientWithoutRedeliveringReadCopy(bool otherTenant)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var suffix = ObjectId.GenerateNewId().ToString();
        var reader = work.Create(new CreateUserRequest { Username = "reader" + suffix, Password = "Local-test-1" });
        var message = work.Attach(new Message("Reviewed delivery", MessageSeverityType.Info));
        await message.DistributeAsync(reader.Id);
        await work.SaveChanges();
        var original = work.Query<MessageDistribution>().Single(row => row.MessageId == message.Id);
        original.IsRead = true;
        await work.SaveChanges();

        using var admin = SuperAdminClient;
        var tenantCode = otherTenant ? "desk" + suffix : "";
        if (otherTenant)
        {
            work.Create(new CreateTenantRequest { Code = tenantCode, Name = tenantCode });
            await work.SaveChanges();
        }
        string selectedId;
        using (var scope = RootService.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode))
        {
            var directory = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var selected = directory.Create(new CreateUserRequest { Username = "staff" + suffix, Password = "Local-test-2" });
            await directory.SaveChanges();
            selectedId = selected.Id;
        }
        var (review, _) = await admin.PostGqlRequest("""
            query($id: String!) { messages(filter: { id: { eq: $id } }) { items { revision } } }
            """, new { id = message.Id });
        var revision = Assert.Single(review["data"]!["messages"]!["items"]!.AsArray())!["revision"]!.GetValue<string>();
        if (!otherTenant)
        {
            using var personnel = SuperAdminClient;
            var current = await personnel.ReadIdentityRevision("users", selectedId);
            var (deleted, _) = await personnel.PostGqlRequest("""
                mutation($targets: [RevisionTargetInput!]!) { deleteUser(targets: $targets) }
                """, new { targets = new[] { new { id = selectedId, revision = current } } });
            Assert.Null(deleted["errors"]);
            Assert.True(deleted["data"]!["deleteUser"]!.GetValue<bool>());
        }
        using (var directoryScope = RootService.CreateScope())
        {
            var directory = directoryScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.False(directory.Query<IAuthUser>().Any(user => user.Id == selectedId));
            if (otherTenant)
            {
                using var tenant = directoryScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
                Assert.True(directory.Query<IAuthUser>().Any(user => user.Id == selectedId));
            }
        }

        var request = new { messageId = message.Id, revision, toUserIds = new[] { reader.Id, selectedId } };
        using var response = await admin.PostAsJsonAsync("/graphql", new { query = ManualSend, variables = new { request } });
        var (result, _) = await response.ParseGraphQLResponse(ignoreError: true);

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = read.Query<Message>().Single(item => item.Id == message.Id);
        var copies = read.Query<MessageDistribution>().Where(row => row.MessageId == message.Id).ToList();
        await TestExtensions.WriteBusinessEvidence(nameof(ManualSendRejectsUnavailableRecipientWithoutRedeliveringReadCopy),
            new { otherTenant, request, response.StatusCode, result, saved.Revision,
                copies = copies.Select(row => new { row.Id, row.ToUserId, row.IsRead, row.Generation }) });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        var error = Assert.Single(result["errors"]!.AsArray())!;
        Assert.Equal("sendMessage", (string?)Assert.Single(error["path"]!.AsArray()));
        Assert.Equal("Conflict", (string?)error["extensions"]!["code"]);
        Assert.Equal("SelectionChanged", (string?)error["extensions"]!["reason"]);
        Assert.Equal("toUserIds", (string?)error["extensions"]!["field"]);
        Assert.Contains("收件人", (string)error["message"]!);
        Assert.Null(result["data"]?["sendMessage"]);
        Assert.Equal(revision, saved.Revision);
        var copy = Assert.Single(copies);
        Assert.Equal(original.Id, copy.Id);
        Assert.Equal(reader.Id, copy.ToUserId);
        Assert.Equal(original.Generation, copy.Generation);
        Assert.True(copy.IsRead);
    }

    // pims 宿主放行全部：宿主超管可向其他租户用户投递，原已读副本按 V11 Redeliver 重新激活。
    [Fact]
    public async Task ManualSendAllowsCrossTenantRecipientUnderPimsHostScope()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var suffix = ObjectId.GenerateNewId().ToString();
        var reader = work.Create(new CreateUserRequest { Username = "reader" + suffix, Password = "Local-test-1" });
        var message = work.Attach(new Message("Cross tenant delivery", MessageSeverityType.Info));
        await message.DistributeAsync(reader.Id);
        await work.SaveChanges();
        var original = work.Query<MessageDistribution>().Single(row => row.MessageId == message.Id);
        original.IsRead = true;
        await work.SaveChanges();

        using var admin = SuperAdminClient;
        var tenantCode = "desk" + suffix;
        work.Create(new CreateTenantRequest { Code = tenantCode, Name = tenantCode });
        await work.SaveChanges();
        string selectedId;
        using (var scope = RootService.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode))
        {
            var directory = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var selected = directory.Create(new CreateUserRequest { Username = "staff" + suffix, Password = "Local-test-2" });
            await directory.SaveChanges();
            selectedId = selected.Id;
        }
        var (review, _) = await admin.PostGqlRequest("""
            query($id: String!) { messages(filter: { id: { eq: $id } }) { items { revision } } }
            """, new { id = message.Id });
        var revision = Assert.Single(review["data"]!["messages"]!["items"]!.AsArray())!["revision"]!.GetValue<string>();

        var request = new { messageId = message.Id, revision, toUserIds = new[] { reader.Id, selectedId } };
        var (result, _) = await admin.PostGqlRequest(ManualSend, new { request });
        Assert.Null(result["errors"]);
        Assert.True(result["data"]!["sendMessage"]!.GetValue<bool>());

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var copies = read.Query<MessageDistribution>().Where(row => row.MessageId == message.Id).ToList();
        Assert.Equal(2, copies.Count);
        var redelivered = copies.Single(row => row.ToUserId == reader.Id);
        Assert.Equal(original.Id, redelivered.Id);
        Assert.False(redelivered.IsRead);
        Assert.NotEqual(original.Generation, redelivered.Generation);
        Assert.Contains(copies, row => row.ToUserId == selectedId && !row.IsRead);
    }

    [Fact]
    public async Task ManualSendAcceptsDuplicateHostRecipientOnce()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reader = work.Create(new CreateUserRequest { Username = "reader" + ObjectId.GenerateNewId(), Password = "Local-test-1" });
        var message = work.Attach(new Message("Host copy", MessageSeverityType.Info));
        await work.SaveChanges();

        using var admin = SuperAdminClient;
        var request = new { messageId = message.Id, revision = message.Revision, toUserIds = new[] { reader.Id, reader.Id } };
        var (result, _) = await admin.PostGqlRequest(ManualSend, new { request });

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = read.Query<Message>().Single(item => item.Id == message.Id);
        var copy = Assert.Single(read.Query<MessageDistribution>().Where(row => row.MessageId == message.Id).ToList());
        await TestExtensions.WriteBusinessEvidence(nameof(ManualSendAcceptsDuplicateHostRecipientOnce),
            new { request, result, saved.Revision, copy.Id, copy.ToUserId, copy.IsRead, copy.Generation, copy.TenantCode });
        Assert.Null(result["errors"]);
        Assert.True(result["data"]!["sendMessage"]!.GetValue<bool>());
        Assert.NotEqual(request.revision, saved.Revision);
        Assert.Equal(reader.Id, copy.ToUserId);
        Assert.Equal("", copy.TenantCode);
        Assert.False(copy.IsRead);
        Assert.True(string.IsNullOrEmpty(copy.Generation));
    }

    [Fact]
    public async Task ManualSendWithEmptySelectionLeavesTheBodyAndDeliveriesUntouched()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("Unsent notice", MessageSeverityType.Info));
        await work.SaveChanges();

        using var admin = SuperAdminClient;
        var request = new { messageId = message.Id, revision = message.Revision, toUserIds = Array.Empty<string>() };
        var (result, _) = await admin.PostGqlRequest(ManualSend, new { request });

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = read.Query<Message>().Single(item => item.Id == message.Id);
        var hasCopies = read.Query<MessageDistribution>().Any(row => row.MessageId == message.Id);
        await TestExtensions.WriteBusinessEvidence(nameof(ManualSendWithEmptySelectionLeavesTheBodyAndDeliveriesUntouched),
            new { request, result, saved.Revision, hasCopies });
        Assert.Null(result["errors"]);
        Assert.True(result["data"]!["sendMessage"]!.GetValue<bool>());
        Assert.Equal(request.revision, saved.Revision);
        Assert.False(hasCopies);
    }

    [Fact]
    public async Task ManagementRecipientFilterNarrowsVisibleMessagesBeforePaging()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var name = "recipient" + ObjectId.GenerateNewId();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        var messages = Enumerable.Range(0, 4).Select(i => work.Attach(new Message($"Notice {i}", MessageSeverityType.Info))).ToArray();
        foreach (var message in messages.Take(3))
            await message.DistributeAsync(recipient.Id);
        await messages[3].DistributeAsync(GeexConstants.SuperAdminId);
        await work.SaveChanges();
        const string query = """
            query($recipient: String!, $ids: [String!]!) {
              messages(toUserId: $recipient, filter: { id: { in: $ids } }, skip: 1, take: 1) {
                totalCount items { id }
              }
            }
            """;
        var variables = new { recipient = recipient.Id, ids = new[] { messages[0].Id, messages[1].Id, messages[3].Id } };
        using var admin = SuperAdminClient;
        var (response, text) = await admin.PostGqlRequest(query, variables);
        response["errors"].ShouldBeNull(text);
        var page = response["data"]!["messages"]!;
        page["totalCount"]!.GetValue<int>().ShouldBe(2);
        page["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBeOneOf(messages[0].Id, messages[1].Id);
        using var inbox = UserClient(name);
        var (restricted, body) = await inbox.PostGqlRequest(query, variables);
        restricted["errors"].ShouldBeNull(body);
        restricted["data"]!["messages"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task MessageTimeFiltersByTheStoredCreationTime()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("Time filter", MessageSeverityType.Info));
        await work.SaveChanges();
        using var client = SuperAdminClient;
        var (response, text) = await client.PostGqlRequest("""
            query($id: String!) {
              recent: messages(filter: { id: { eq: $id }, time: { gt: "2000-01-01T00:00:00Z" } }) {
                items { id }
              }
              earlier: messages(filter: { id: { eq: $id }, time: { lt: "2000-01-01T00:00:00Z" } }) {
                totalCount
              }
            }
            """, new { id = message.Id });
        response["errors"].ShouldBeNull(text);
        var data = response["data"]!;
        data["recent"]!["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(message.Id);
        data["earlier"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("send")]
    [InlineData("delete")]
    public async Task ReviewedMessageCannotBeChangedOrDeliveredAfterCorrection(string action)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("Original", MessageSeverityType.Info));
        await work.SaveChanges();
        using var first = SuperAdminClient;
        using var second = SuperAdminClient;
        var (snapshot, _) = await first.PostGqlRequest("""
            query($id: String!) { messages(filter: { id: { eq: $id } }) { items { id title revision } } }
            """, new { id = message.Id });
        var original = Assert.Single(snapshot["data"]!["messages"]!["items"]!.AsArray())!;
        Assert.Equal("Original", (string?)original["title"]);
        var input = new { id = message.Id, revision = (string)original["revision"]!, user = GeexConstants.SuperAdminId };
        await second.PostGqlRequest("""
            mutation($revision: String!, $id: String!) { editMessage(request: { id: $id, revision: $revision, text: "Corrected" }) }
            """, input);
        var command = action switch
        {
            "send" => "mutation($revision: String!, $id: String!, $user: String!) { sendMessage(request: { messageId: $id, revision: $revision, toUserIds: [$user] }) }",
            "delete" => "mutation($revision: String!, $id: String!) { deleteMessage(request: { messageId: $id, revision: $revision }) }",
            _ => "mutation($revision: String!, $id: String!) { editMessage(request: { id: $id, revision: $revision, text: \"Old draft\" }) }"
        };
        var (result, _) = await first.PostGqlRequest(command, input, ignoreError: true);
        using var scope = RootService.CreateScope();
        var read = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Assert.Equal("Corrected", read.Query<Message>().SingleOrDefault(x => x.Id == message.Id)?.Title);
        Assert.False(read.Query<MessageDistribution>().Any(x => x.MessageId == message.Id));
        Assert.Equal("RevisionChanged", (string?)result["errors"]![0]!["extensions"]!["reason"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgingAnEarlierDeliveryCannotHideItsReplacement(bool revoke)
    {
        var name = "receipt" + ObjectId.GenerateNewId();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        var message = work.Attach(new Message("Delivery", MessageSeverityType.Info));
        await message.DistributeAsync(recipient.Id);
        await work.SaveChanges();
        const string query = "query { unreadMessages(take: 10) { items { id title receipt { id generation } } } }";
        using var first = UserClient(name);
        var (before, _) = await first.PostGqlRequest(query);
        var original = Assert.Single(before["data"]!["unreadMessages"]!["items"]!.AsArray())!;
        Assert.Equal(message.Id, (string?)original["id"]);
        if (revoke)
        {
            await work.Request(new DeleteMessageDistributionsRequest { Revision = message.Revision, MessageId = message.Id, UserIds = [recipient.Id] });
            await work.SaveChanges();
        }
        await message.DistributeAsync(recipient.Id);
        await work.SaveChanges();
        const string mark = "mutation($request: MarkMessagesReadRequest!) { markMessagesRead(request: $request) }";
        var request = new { userId = recipient.Id, receipts = new[] { original["receipt"] } };
        var (stale, _) = await first.PostGqlRequest(mark, new { request }, ignoreError: true);
        Assert.Equal("SelectionChanged", (string?)stale["errors"]![0]!["extensions"]!["reason"]);
        using var login = UserClient(name);
        var (after, _) = await login.PostGqlRequest(query);
        var replacement = Assert.Single(after["data"]!["unreadMessages"]!["items"]!.AsArray())!;
        Assert.Equal(message.Id, (string?)replacement["id"]);
        Assert.Equal(!revoke, (string?)original["receipt"]!["id"] == (string?)replacement["receipt"]!["id"]);
        Assert.False(JsonNode.DeepEquals(original["receipt"], replacement["receipt"]));
        await login.PostGqlRequest(mark, new { request = new { userId = recipient.Id, receipts = new[] { replacement["receipt"] } } });
        var (verified, _) = await login.PostGqlRequest(query);
        Assert.Empty(verified["data"]!["unreadMessages"]!["items"]!.AsArray());
    }

    [Fact]
    public async Task ExplicitMessageContextSavesFirstDeliveryAndRedeliveryWithTheBody()
    {
        using var sender = new GeexDbContext(ScopedService);
        var message = sender.Attach(new Message("Explicit delivery", MessageSeverityType.Info));
        var recipient = GeexConstants.SuperAdminId;
        await message.DistributeAsync(recipient);
        message.Distributions.Single().IsRead = true;
        await sender.SaveChanges();
        var first = ReadDelivery();
        Assert.True(first.IsRead);
        var revision = message.Revision;

        await message.DistributeAsync(recipient);
        await sender.SaveChanges();
        var resent = ReadDelivery();
        Assert.False(resent.IsRead);
        Assert.Equal(first.Id, resent.Id);
        Assert.NotEqual(first.Generation, resent.Generation);
        Assert.NotEqual(revision, message.Revision);

        MessageDistribution ReadDelivery()
        {
            using var scope = RootService.CreateScope();
            var read = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var body = read.Query<Message>().Single(x => x.Id == message.Id);
            Assert.Equal(message.Revision, body.Revision);
            var delivery = body.Distributions.Single();
            Assert.Equal(recipient, delivery.ToUserId);
            return delivery;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntrackedMessageCannotStageDeliveryOrResetAReceipt(bool redeliver)
    {
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = setup.Attach(new Message("Tracked delivery", MessageSeverityType.Info));
        var recipient = GeexConstants.SuperAdminId;
        if (redeliver)
        {
            await message.DistributeAsync(recipient);
            message.Distributions.Single().IsRead = true;
        }
        await setup.SaveChanges();

        using var sender = RootService.CreateScope();
        var work = sender.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = work.Query<Message>().Single(x => x.Id == message.Id);
        var copy = work.Query<Message>().AsNoTracking().Single(x => x.Id == message.Id);
        Assert.NotSame(tracked, copy);
        var error = await Record.ExceptionAsync(() => copy.DistributeAsync(recipient));
        if (!redeliver)
        {
            await message.DeleteAsync();
            await setup.SaveChanges();
        }
        await work.SaveChanges();

        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var delivery = saved.Query<MessageDistribution>().SingleOrDefault(x => x.MessageId == message.Id);
        if (redeliver) Assert.True(delivery?.IsRead);
        else Assert.Null(delivery);
        Assert.IsType<InvalidOperationException>(error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALocalReceiptCannotHideAConcurrentWithdrawal(bool includeAnotherDelivery)
    {
        var owner = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = owner.Attach(new Message("Concurrent withdrawal", MessageSeverityType.Info));
        var userId = GeexConstants.SuperAdminId;
        var other = ObjectId.GenerateNewId().ToString();
        string[] recipients = includeAnotherDelivery ? [other, userId] : [userId];
        await message.DistributeAsync(recipients);
        await owner.SaveChanges();
        var request = new DeleteMessageDistributionsRequest
        {
            MessageId = message.Id, Revision = message.Revision, UserIds = [userId]
        };
        using var scope = RootService.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var reviewed = reader.Query<Message>().Single(x => x.Id == message.Id);
        var receipt = reviewed.Distributions.Single(x => x.ToUserId == userId);
        await reader.Request(new MarkMessagesReadRequest { UserId = userId, Receipts = [new(receipt.Id, "")] });
        await owner.Request(request);
        await owner.SaveChanges();

        var failure = await Assert.ThrowsAsync<WriteConflictException>(() => reader.Request(new DeleteMessageDistributionsRequest
        {
            MessageId = reviewed.Id, Revision = reviewed.Revision, UserIds = [.. recipients]
        }));
        Assert.Equal(WriteConflictReason.SelectionChanged, failure.Reason);
        Assert.False(reader.DbContext.Session.IsInTransaction);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var remaining = saved.Query<MessageDistribution>().Where(x => x.MessageId == message.Id).ToList();
        if (includeAnotherDelivery) Assert.Equal(other, Assert.Single(remaining).ToUserId);
        else Assert.Empty(remaining);
        Assert.Equal(message.Revision, saved.Query<Message>().Single(x => x.Id == message.Id).Revision);
    }

    [Fact]
    public async Task RedeliveryWhileAReceiptIsInFlightRejectsTheConditionalWrite()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("Delivery race", MessageSeverityType.Info));
        var userId = ObjectId.GenerateNewId().ToString();
        await message.DistributeAsync(userId);
        await work.SaveChanges();
        var row = message.Distributions.Single();

        using var first = RootService.CreateScope();
        var pending = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await pending.Request(new MarkMessagesReadRequest { UserId = userId, Receipts = [new(row.Id, "")] });
        await message.DistributeAsync(userId);
        await work.SaveChanges();
        await Assert.ThrowsAnyAsync<global::MongoDB.Entities.Exceptions.OptimisticConcurrencyException>(
            () => pending.SaveChanges());
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MessageDistribution>().Single(x => x.Id == row.Id);
        Assert.False(saved.IsRead);
        Assert.False(string.IsNullOrEmpty(saved.Generation));
    }

    [Fact]
    public async Task InboxPagingKeepsReceiptsWithTheirMessagesAndHonorsTheOffset()
    {
        var name = "paging" + ObjectId.GenerateNewId();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        for (var i = 0; i < 3; i++)
            await work.Attach(new Message($"Paged {i}", MessageSeverityType.Info)).DistributeAsync(recipient.Id);
        await work.SaveChanges();

        using var login = UserClient(name);
        var seen = new HashSet<string>();
        for (var skip = 0; skip < 3; skip++)
        {
            var (result, _) = await login.PostGqlRequest("""
                query($skip: Int!) { unreadMessages(skip: $skip, take: 1) { totalCount items { id receipt { id generation } } } }
                """, new { skip });
            var inbox = result["data"]!["unreadMessages"]!;
            Assert.Equal(3, (int)inbox["totalCount"]!);
            var item = Assert.Single(inbox["items"]!.AsArray())!;
            var id = (string)item["id"]!;
            Assert.True(seen.Add(id));
            var delivery = work.Query<MessageDistribution>().Single(x => x.MessageId == id && x.ToUserId == recipient.Id);
            Assert.Equal(delivery.Id, (string?)item["receipt"]!["id"]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagerWithdrawalRequiresEverySelectedDelivery(bool includeDelivered)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var other = work.Create(new CreateUserRequest
            { Username = "other" + ObjectId.GenerateNewId(), Password = "Local-test-1" });
        var message = work.Attach(new Message("Withdraw selected", MessageSeverityType.Info));
        var recipient = GeexConstants.SuperAdminId;
        await message.DistributeAsync(recipient);
        await work.SaveChanges();

        using var admin = SuperAdminClient;
        var request = new
        {
            messageId = message.Id, revision = message.Revision,
            userIds = includeDelivered ? new[] { recipient, other.Id } : new[] { other.Id }
        };
        var (result, _) = await admin.PostGqlRequest("""
            mutation($request: DeleteMessageDistributionsRequest!) { deleteMessageDistributions(request: $request) }
            """, new { request }, ignoreError: true);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var revision = saved.Query<Message>().Single(x => x.Id == message.Id).Revision;
        var delivered = saved.Query<MessageDistribution>().Any(x => x.MessageId == message.Id && x.ToUserId == recipient);
        Assert.Equal(("SelectionChanged", message.Revision, true),
            ((string?)result["errors"]?[0]?["extensions"]?["reason"], revision, delivered));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithdrawalCannotRemoveReplacement(bool recreate)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = GeexConstants.SuperAdminId;
        var message = work.Attach(new Message("Withdraw", MessageSeverityType.Info));
        await message.DistributeAsync(user);
        await work.SaveChanges();
        var reviewed = message.Revision;
        if (recreate)
        {
            await work.Request(new DeleteMessageDistributionsRequest { Revision = message.Revision, MessageId = message.Id, UserIds = [user] });
            await work.SaveChanges();
        }
        await message.DistributeAsync(user);
        await work.SaveChanges();
        using var admin = SuperAdminClient;
        var (result, _) = await admin.PostGqlRequest("""
            mutation($id: String!, $user: String!, $reviewed: String!) {
              deleteMessageDistributions(request: { messageId: $id, revision: $reviewed, userIds: [$user] })
            }
            """, new { id = message.Id, user, reviewed }, ignoreError: true);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<MessageDistribution>().Count(x => x.MessageId == message.Id && x.ToUserId == user).ShouldBe(1);
        ((string?)result["errors"]?[0]?["extensions"]?["reason"]).ShouldBe("SelectionChanged");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecipientCanOnlyWithdrawTheReviewedDelivery(bool read)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var name = "recipient" + ObjectId.GenerateNewId();
        var recipient = work.Create(new CreateUserRequest { Username = name, Password = "Local-test-1" });
        var message = work.Attach(new Message("Inbox withdrawal", MessageSeverityType.Info));
        await message.DistributeAsync(recipient.Id, GeexConstants.SuperAdminId);
        await work.SaveChanges();
        if (read)
        {
            message.Distributions.Single(x => x.ToUserId == recipient.Id).IsRead = true;
            await work.SaveChanges();
        }

        using var client = UserClient(name);
        async Task<string> ReviewedVersion(string inbox)
        {
            var (result, _) = await client.PostGqlRequest(
                $"query {{ {inbox}(take: 10) {{ items {{ id revision receipt {{ id generation }} }} }} }}");
            var row = Assert.Single(result["data"]![inbox]!["items"]!.AsArray())!;
            Assert.Equal(message.Id, (string?)row["id"]);
            return row["revision"]!.GetValue<string>();
        }

        const string withdraw = """
            mutation($id: String!, $user: String!, $revision: String!) {
              deleteMessageDistributions(request: { messageId: $id, revision: $revision, userIds: [$user] })
            }
            """;
        var revision = await ReviewedVersion(read ? "readMessages" : "unreadMessages");
        await message.DistributeAsync(recipient.Id);
        await work.SaveChanges();
        var (stale, _) = await client.PostGqlRequest(withdraw,
            new { id = message.Id, user = recipient.Id, revision }, ignoreError: true);
        Assert.Equal("SelectionChanged", (string?)stale["errors"]![0]!["extensions"]!["reason"]);
        var current = await ReviewedVersion("unreadMessages");
        Assert.NotEqual(revision, current);
        var (removed, _) = await client.PostGqlRequest(withdraw,
            new { id = message.Id, user = recipient.Id, revision = current });
        Assert.True((bool)removed["data"]!["deleteMessageDistributions"]!);
        using var check = RootService.CreateScope();
        var remaining = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MessageDistribution>()
            .Where(x => x.MessageId == message.Id).ToList();
        Assert.Equal(GeexConstants.SuperAdminId, Assert.Single(remaining).ToUserId);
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
        var receipt = other.Distributions.Single(x => x.ToUserId == first);
        var (_, read) = await admin.PostGqlRequest("""
            mutation($id: String!, $user: String!) {
                markMessagesRead(request: { receipts: [{ id: $id, generation: "" }], userId: $user })
            }
            """, new { id = receipt.Id, user = first });
        read.ShouldNotContain("errors");
        const string withdraw = """
            mutation($id: String!, $user: String!, $revision: String!) {
                deleteMessageDistributions(request: { messageId: $id, revision: $revision, userIds: [$user] })
            }
            """;
        var request = new { id = target.Id, user = first, revision = target.Revision };
        var (data, response) = await admin.PostGqlRequest(withdraw, request);
        response.ShouldNotContain("errors");
        data["data"]!["deleteMessageDistributions"]!.GetValue<bool>().ShouldBeTrue();
        var (again, _) = await admin.PostGqlRequest(withdraw, request, ignoreError: true);
        ((string?)again["errors"]?[0]?["extensions"]?["reason"]).ShouldBe("SelectionChanged");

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
            "read" => "mutation { markMessagesRead(request: { receipts: [{ id: \"MESSAGE\", generation: \"\" }], userId: \"OTHER\" }) }",
            "withdraw" => "mutation { deleteMessageDistributions(request: { revision: \"VERSION\", messageId: \"MESSAGE\", userIds: [\"OTHER\"] }) }",
            "delete" => "mutation { deleteMessage(request: { revision: \"VERSION\", messageId: \"MESSAGE\" }) }",
            "edit" => "mutation { editMessage(request: { revision: \"VERSION\", id: \"MESSAGE\", text: \"错误内容\" }) }",
            "send" => "mutation { sendMessage(request: { revision: \"VERSION\", messageId: \"MESSAGE\", toUserIds: [\"OTHER\"] }) }",
            _ => "query { messages(filter: { id: { eq: \"MESSAGE\" } }) { totalCount } }"
        };
        var (result, _) = await client.PostGqlRequest(query.Replace("MESSAGE", message.Id).Replace("OTHER", other.Id).Replace("VERSION", message.Revision),
            new { }, ignoreError: true);
        if (operation == "list") result["data"]!["messages"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
        else result["errors"].ShouldNotBeNull();

        await client.PostGqlRequest("""
            mutation($id: String!, $user: String!) { markMessagesRead(request: { receipts: [{ id: $id, generation: "" }], userId: $user }) }
            """, new { id = message.Distributions.Single(x => x.ToUserId == recipient.Id).Id, user = recipient.Id });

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
        string hostId, hostDelivery;
        using (var host = RootService.CreateScope())
        using (host.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(""))
        using (host.ServiceProvider.GetRequiredService<ICurrentUser>().Change(manager.Id))
        {
            var outside = host.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var message = (Message)await outside.Request(new CreateMessageRequest { Text = "宿主消息", Severity = MessageSeverityType.Info });
            await message.DistributeAsync(manager.Id);
            await outside.SaveChanges();
            hostId = message.Id;
            hostDelivery = message.Distributions.Single().Id;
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
        var inbox = await work.Request(new GetUnreadMessagesRequest());
        // pims 公共消息放行：宿主公共消息按收件人可见，标读按投递人成功（V11 为不可见且标读冲突）。
        inbox.Messages.Any(x => x.Id == hostId).ShouldBeTrue();
        await work.Request(new MarkMessagesReadRequest { UserId = manager.Id, Receipts = [new(hostDelivery, "")] });
        await Assert.ThrowsAsync<WriteConflictException>(() => work.Request(
            new DeleteMessageDistributionsRequest { Revision = "", MessageId = hostId, UserIds = [manager.Id] }));
        await work.SaveChanges();
        await work.Request(new AuthorizeRequest
        {
            AuthorizeTargetType = AuthorizeTargetType.User,
            Target = manager.Id,
            PermissionRevision = work.GetEnforcer().ReadUserGrants(manager.Id).Revision,
            AllowedPermissions = [MessagingPermission.Manage]
        });
        await work.SaveChanges();
        var visible = await Visible();
        visible.ShouldContain(local.Id);
        visible.ShouldContain(authored.Id);
        visible.ShouldNotContain(hostId);
        using var check = RootService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MessageDistribution>()
            .Single(x => x.MessageId == hostId).IsRead.ShouldBeTrue();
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
        const string edit = "mutation($id: String!, $revision: String!) { editMessage(request: { id: $id, revision: $revision, text: \"管理员修订\" }) }";
        async Task<int> Count(string id)
        {
            var (result, _) = await client.PostGqlRequest(query, new { id });
            return result["data"]!["messages"]!["totalCount"]!.GetValue<int>();
        }

        (await Count(local.Id)).ShouldBe(0);
        using var admin = SuperAdminClient;
        await admin.PostGqlRequest(
            "mutation($request: AuthorizeRequest!) { authorize(request: $request) }",
            new { request = new { target = manager.Id, authorizeTargetType = "User",
                permissionRevision = await admin.ReadUserGrantRevision(manager.Id), allowedPermissions = new[] { "messaging_admin_manageMessages" } } });
        (await Count(local.Id)).ShouldBe(1);
        (await Count(foreign.Id)).ShouldBe(0);
        await client.PostGqlRequest(edit, new { id = local.Id, revision = local.Revision });
        var (denied, _) = await client.PostGqlRequest(edit, new { id = foreign.Id, revision = foreign.Revision }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        var (all, _) = await admin.PostGqlRequest(query, new { id = foreign.Id });
        all["data"]!["messages"]!["totalCount"]!.GetValue<int>().ShouldBe(0);

        using var read = RootService.CreateScope();
        var messages = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>();
        messages.Single(message => message.Id == local.Id).Title.ShouldBe("管理员修订");
        // pims 宿主放行全部：宿主直查可见其他租户消息（管理查询 ManageableMessages 仍按租户限定）。
        messages.Any(message => message.Id == foreign.Id).ShouldBeTrue();
        using var current = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>()
            .Single(message => message.Id == foreign.Id).Title.ShouldBe("其他租户");
    }

    [Fact]
    public async Task MessageEditorRejectsUnknownTargetsAndBlankTitles()
    {
        using var admin = SuperAdminClient;
        var (missing, _) = await admin.PostGqlRequest("mutation($id: String!) { editMessage(request: { id: $id, revision: \"missing\" }) }",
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
        var (detail, _) = await client.PostGqlRequest("""
            query($id: String!) { messages(filter: { id: { eq: $id } }) { items { revision } } }
            """, new { id });
        var revision = (string)detail["data"]!["messages"]!["items"]![0]!["revision"]!;
        const string delete = "mutation($id: String!, $revision: String!) { deleteMessage(request: { messageId: $id, revision: $revision }) }";
        using var stranger = UserClient(other.Username);
        var (denied, _) = await stranger.PostGqlRequest(delete, new { id, revision }, ignoreError: true);
        var (result, _) = await client.PostGqlRequest(delete, new { id, revision }, ignoreError: true);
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
        string messageId, revision;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var message = (Message)await uow.Request(new CreateMessageRequest { Text = "delete me" });
            await message.DistributeAsync(GeexConstants.SuperAdminId, ObjectId.GenerateNewId().ToString());
            await uow.SaveChanges();
            messageId = message.Id;
            revision = message.Revision;
            messageId.ShouldNotBeNull();
        }

        var client = SuperAdminClient;
        var mutation = """
            mutation($id: String!, $revision: String!) {
                deleteMessage(request: { messageId: $id, revision: $revision })
            }
            """;
        var (responseData, responseString) = await client.PostGqlRequest(mutation, new { id = messageId, revision });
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
        var send = new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [recipient] };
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
        await Assert.ThrowsAsync<WriteConflictException>(() => saved.Request(send));
        var latest = saved.Query<Message>().Single(x => x.Id == message.Id);
        await saved.Request(send with { Revision = latest.Revision });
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
        await sender.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [GeexConstants.SuperAdminId] });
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
