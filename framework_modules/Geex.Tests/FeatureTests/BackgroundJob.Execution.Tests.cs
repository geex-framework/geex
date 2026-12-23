using System.Diagnostics;
using Geex.ClientNotification;
using Geex.Extensions.BackgroundJob;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Extensions.BackgroundJob.Gql.Types;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Providers;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using HotChocolate.Subscriptions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class BackgroundJobExecutionTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavedTaskRunsOnlyAfterCommit(bool commit)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        _ = work.StartExplicitTransaction();
        var job = new Probe();
        work.ScheduleFireAndForgetTask(job, afterSaveChange: true);
        work.Attach(new Message("task marker", MessageSeverityType.Info));
        await work.SaveChanges();
        await work.SaveChanges();
        try { await job.AssertNotStarted(); }
        catch { await work.DbContext.AbortTransactionAsync(); throw; }
        if (commit)
        {
            await work.CommitExplicitTransaction();
            await job.Started.Task.WaitAsync(Timeout);
            await work.SaveChanges();
            await job.AssertNotRepeated();
        }
        else
        {
            await work.DbContext.AbortTransactionAsync();
            await job.AssertNotStarted();
        }
    }

    [Fact]
    public async Task ExplicitCommitDoesNotDispatchUnsavedWork()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        _ = work.StartExplicitTransaction();
        await work.SaveChanges();
        var job = new Probe();
        work.ScheduleFireAndForgetTask(job, afterSaveChange: true);
        await work.CommitExplicitTransaction();
        await job.AssertNotStarted();
        await work.SaveChanges();
        await job.Started.Task.WaitAsync(Timeout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrdinarySavesConsumeATaskOnlyOnce(bool supportsTransaction)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = supportsTransaction;
        var job = new Probe();
        work.ScheduleFireAndForgetTask(job, afterSaveChange: true);
        await work.SaveChanges();
        await job.Started.Task.WaitAsync(Timeout);
        await work.SaveChanges();
        await job.AssertNotRepeated();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotificationsFollowCommittedChanges(bool org)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var userId = ObjectId.GenerateNewId().ToString();
        var topic = org ? nameof(ClientNotifySubscription.OnPublicNotify) : $"{nameof(ClientNotifySubscription.OnPrivateNotify)}:{userId}";
        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var sender = ScopedService.GetRequiredService<ITopicEventSender>();
        await using var stream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(topic, timeout.Token);
        await using var events = stream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);
        await CheckQueue();
        await Exercise(commit: false);
        await Exercise(commit: true);
        if (org)
        {
            await EditDetails(commit: false);
            await EditDetails(commit: true);
        }

        async Task EditDetails(bool commit)
        {
            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var entity = work.Query<Org>().Single(x => x.Code == userId);
            var name = "Edited " + userId;
            _ = work.StartExplicitTransaction();
            try
            {
                entity.UpdateOrg(UpdateOrgRequest.New(entity.Id, entity.Revision, name));
                await work.SaveChanges();
                entity.UpdateOrg(UpdateOrgRequest.New(entity.Id, entity.Revision, orgType: OrgTypeEnum.Company));
                await work.SaveChanges();
                await CheckQueue();
                if (commit) await work.CommitExplicitTransaction();
            }
            finally
            {
                if (work.IsInExplicitTransaction) await work.DbContext.AbortTransactionAsync();
            }

            if (commit)
            {
                (await events.MoveNextAsync()).ShouldBeTrue();
                events.Current.Value.ShouldBe(DataChangeType.Org.Value);
                await work.Request(UpdateOrgRequest.New(entity.Id, entity.Revision, name, entity.Code, entity.OrgType));
                await work.SaveChanges();
            }
            await CheckQueue();
            using var read = ScopedService.CreateScope();
            var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>().Single(x => x.Code == userId);
            saved.Name.ShouldBe(commit ? name : "Org " + userId);
            saved.OrgType.ShouldBe(commit ? OrgTypeEnum.Company : OrgTypeEnum.Default);
        }

        async Task Exercise(bool commit)
        {
            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var message = work.Attach(new Message("commit marker", MessageSeverityType.Info));
            await work.SaveChanges();
            _ = work.StartExplicitTransaction();
            try
            {
                if (org)
                    work.Attach(new Org(userId, "Org " + userId));
                else
                    await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [userId] });

                await work.SaveChanges();
                if (org) work.Attach(new Org(userId + "2", "Org 2 " + userId));
                await work.SaveChanges();
                await CheckQueue();
                if (commit)
                {
                    await work.CommitExplicitTransaction();
                    (await events.MoveNextAsync()).ShouldBeTrue();
                    events.Current.Value.ShouldBe(org ? DataChangeType.Org.Value : message.Id);
                    await work.SaveChanges();
                }
            }
            finally
            {
                if (work.IsInExplicitTransaction) await work.DbContext.AbortTransactionAsync();
            }

            await CheckQueue();
            using var check = ScopedService.CreateScope();
            var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (org)
                reader.Query<Org>().Any(x => x.Code == userId).ShouldBe(commit);
            else
                reader.Query<MessageDistribution>().Any(x => x.MessageId == message.Id && x.ToUserId == userId).ShouldBe(commit);
        }

        async Task CheckQueue()
        {
            // 同一订阅按发布顺序消费, 用标记检查此前是否有未提交或重复的通知.
            var mark = Guid.NewGuid().ToString();
            await sender.SendAsync(topic, new ClientNotifyEnvelope { Kind = "test", Value = mark }, timeout.Token);
            (await events.MoveNextAsync()).ShouldBeTrue();
            events.Current.Value.ShouldBe(mark);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevisionNoticeFollowsCommitAndCoalescesChanges(bool commit)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var tenant = "changes-" + ObjectId.GenerateNewId();
        using var selected = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenant);
        var topic = "OnDataChange:" + tenant;
        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var sender = ScopedService.GetRequiredService<ITopicEventSender>();
        await using var stream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(topic, timeout.Token);
        await using var events = stream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);
        _ = work.StartExplicitTransaction();
        var message = work.Attach(new Message("initial", MessageSeverityType.Info));
        await work.SaveChanges();
        message.Title = "updated";
        await work.SaveChanges();
        await Drain(false);
        if (commit) await work.CommitExplicitTransaction();
        else await work.DbContext.AbortTransactionAsync();
        await Drain(commit);
        if (!commit) return;
        await work.SaveChanges();
        await Drain(false);
        await message.DeleteAsync();
        await work.SaveChanges();
        await Drain(true);

        async Task Drain(bool changed)
        {
            var marker = Guid.NewGuid().ToString();
            await sender.SendAsync(topic, new ClientNotifyEnvelope { Kind = "test", Value = marker }, timeout.Token);
            if (changed)
            {
                (await events.MoveNextAsync()).ShouldBeTrue();
                events.Current.Kind.ShouldBe(nameof(DataChangeClientNotify));
                events.Current.EventId.ShouldNotBeNullOrWhiteSpace();
                events.Current.Value.ShouldBe(nameof(Message));
            }
            (await events.MoveNextAsync()).ShouldBeTrue();
            events.Current.Value.ShouldBe(marker);
        }
    }

    [Fact]
    public async Task EmptyRecipientListDoesNotBroadcastMessage()
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("Private", MessageSeverityType.Info));
        await work.SaveChanges();
        const string topic = nameof(ClientNotifySubscription.OnPublicNotify);
        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var sender = ScopedService.GetRequiredService<ITopicEventSender>();
        await using var stream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(topic, timeout.Token);
        await using var events = stream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);

        await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [] });
        await work.SaveChanges();
        var marker = Guid.NewGuid().ToString();
        await sender.SendAsync(topic, new ClientNotifyEnvelope { Kind = "test", Value = marker }, timeout.Token);
        (await events.MoveNextAsync()).ShouldBeTrue();
        events.Current.Value.ShouldBe(marker);
        using var scope = RootService.CreateScope();
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MessageDistribution>()
            .Any(row => row.MessageId == message.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task ConcurrentFirstDeliveryNotifiesOnlyTheCommittedRecipientOnce()
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var recipient = ObjectId.GenerateNewId().ToString();
        var topic = $"{nameof(ClientNotifySubscription.OnPrivateNotify)}:{recipient}";
        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var sender = ScopedService.GetRequiredService<ITopicEventSender>();
        await using var stream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(topic, timeout.Token);
        await using var events = stream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);
        var first = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = first.Attach(new Message("Handover", MessageSeverityType.Info));
        await first.SaveChanges();
        using var concurrent = RootService.CreateScope();
        var second = concurrent.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var send = new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [recipient] };
        await first.Request(send);
        await second.Request(send);
        await first.SaveChanges();
        await second.SaveChanges();

        var marker = Guid.NewGuid().ToString();
        await sender.SendAsync(topic, new ClientNotifyEnvelope { Kind = "test", Value = marker }, timeout.Token);
        (await events.MoveNextAsync()).ShouldBeTrue();
        events.Current.Value.ShouldBe(message.Id);
        (await events.MoveNextAsync()).ShouldBeTrue();
        events.Current.Value.ShouldBe(marker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevokeBeforeCommitNotifiesOnlyRemainingRecipients(bool saveBeforeRevoke)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("Handover", MessageSeverityType.Info));
        var removed = ObjectId.GenerateNewId().ToString();
        var retained = ObjectId.GenerateNewId().ToString();
        await work.SaveChanges();
        // 即使其他租户有同一消息/收件人组合, 当前事务撤回的投递也不能触发通知.
        using (var other = RootService.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("other-" + message.Id))
        {
            var foreign = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
            foreign.Attach(new MessageDistribution(message.Id, removed));
            await foreign.SaveChanges();
        }

        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var sender = ScopedService.GetRequiredService<ITopicEventSender>();
        string Topic(string user) => $"{nameof(ClientNotifySubscription.OnPrivateNotify)}:{user}";
        await using var removedStream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(Topic(removed), timeout.Token);
        await using var retainedStream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(Topic(retained), timeout.Token);
        await using var removedEvents = removedStream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);
        await using var retainedEvents = retainedStream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);

        _ = work.StartExplicitTransaction();
        await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [removed, retained] });
        if (saveBeforeRevoke) await work.SaveChanges();
        await work.Request(new DeleteMessageDistributionsRequest { Revision = message.Revision, MessageId = message.Id, UserIds = [removed] });
        await work.SaveChanges();
        await work.CommitExplicitTransaction();

        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var links = saved.Query<MessageDistribution>().Where(row => row.MessageId == message.Id).ToList();
        links.ShouldHaveSingleItem().ToUserId.ShouldBe(retained);
        (await retainedEvents.MoveNextAsync()).ShouldBeTrue();
        retainedEvents.Current.Value.ShouldBe(message.Id);
        var marker = Guid.NewGuid().ToString();
        await sender.SendAsync(Topic(removed), new ClientNotifyEnvelope { Kind = "test", Value = marker }, timeout.Token);
        (await removedEvents.MoveNextAsync()).ShouldBeTrue();
        removedEvents.Current.Value.ShouldBe(marker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingANewMessageDiscardsItAndAnyPendingDeliveries(bool send)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = await work.Request(new CreateMessageRequest { Text = "Draft", Severity = MessageSeverityType.Info });
        var recipient = ObjectId.GenerateNewId().ToString();
        var topic = $"{nameof(ClientNotifySubscription.OnPrivateNotify)}:{recipient}";
        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var sender = ScopedService.GetRequiredService<ITopicEventSender>();
        await using var stream = await receiver.SubscribeAsync<ClientNotifyEnvelope>(topic, timeout.Token);
        await using var events = stream.ReadEventsAsync().GetAsyncEnumerator(timeout.Token);

        if (send) await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [recipient] });
        (await work.Request(new DeleteMessageRequest(message.Id, message.Revision))).ShouldBeTrue();
        await work.SaveChanges();

        using var scope = RootService.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<Message>().Any(row => row.Id == message.Id).ShouldBeFalse();
        saved.Query<MessageDistribution>().Any(row => row.MessageId == message.Id).ShouldBeFalse();
        var marker = Guid.NewGuid().ToString();
        await sender.SendAsync(topic, new ClientNotifyEnvelope { Kind = "test", Value = marker }, timeout.Token);
        (await events.MoveNextAsync()).ShouldBeTrue();
        events.Current.Value.ShouldBe(marker);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReadAndResendFollowCallOrderBeforeCommit(bool persisted, bool resend)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = await work.Request(new CreateMessageRequest { Text = "Mark read", Severity = MessageSeverityType.Info });
        var recipient = ObjectId.GenerateNewId().ToString();
        var other = ObjectId.GenerateNewId().ToString();
        await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [recipient, other] });
        if (persisted) await work.SaveChanges();
        var delivery = work.Query<MessageDistribution>().Single(x => x.MessageId == message.Id && x.ToUserId == recipient);
        await work.Request(new MarkMessagesReadRequest { Receipts = [new(delivery.Id, delivery.Generation ?? "")], UserId = recipient });
        if (resend) await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [recipient] });
        await work.SaveChanges();

        using var scope = RootService.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var deliveries = saved.Query<MessageDistribution>().Where(row => row.MessageId == message.Id).ToList();
        deliveries.Count.ShouldBe(2);
        deliveries.Single(row => row.ToUserId == recipient).IsRead.ShouldBe(!resend);
        deliveries.Single(row => row.ToUserId == other).IsRead.ShouldBeFalse();
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task SavedDeliveriesAndBodyBecomeVisibleTogetherAfterRemoval(bool deleteMessage, bool commit, bool supportsTransaction)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = await work.Request(new CreateMessageRequest { Text = "Recall", Severity = MessageSeverityType.Info });
        var recipient = ObjectId.GenerateNewId().ToString();
        var other = ObjectId.GenerateNewId().ToString();
        await work.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [recipient, other] });
        await work.SaveChanges();

        (bool body, bool target, bool other) ReadSaved()
        {
            using var scope = RootService.CreateScope();
            var reader = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var body = reader.Query<Message>().Any(x => x.Id == message.Id);
            var deliveries = reader.Query<MessageDistribution>().Where(x => x.MessageId == message.Id).ToList();
            return (body, deliveries.Any(x => x.ToUserId == recipient), deliveries.Any(x => x.ToUserId == other));
        }

        ReadSaved().ShouldBe((true, true, true));
        work.DbContext.SupportTransaction = supportsTransaction;
        if (!supportsTransaction)
        {
            if (deleteMessage)
                await Should.ThrowAsync<InvalidOperationException>(() => work.Request(new DeleteMessageRequest(message.Id, message.Revision)));
            else
                await Should.ThrowAsync<InvalidOperationException>(() => work.Request(
                    new DeleteMessageDistributionsRequest { Revision = message.Revision, MessageId = message.Id, UserIds = [recipient] }));
            if (commit) await work.SaveChanges();
            ReadSaved().ShouldBe((true, true, true));
            return;
        }
        if (deleteMessage)
            (await work.Request(new DeleteMessageRequest(message.Id, message.Revision))).ShouldBeTrue();
        else
            await work.Request(new DeleteMessageDistributionsRequest { Revision = message.Revision, MessageId = message.Id, UserIds = [recipient] });
        var before = ReadSaved();
        if (commit) await work.SaveChanges();
        else if (work.DbContext.Session.IsInTransaction) await work.DbContext.AbortTransactionAsync();
        var after = ReadSaved();
        after.ShouldBe((!commit || !deleteMessage, !commit, !commit || !deleteMessage));
        before.ShouldBe((true, true, true));
    }

    [Fact]
    public async Task CancellationRetainsIdUntilTaskExits()
    {
        var scheduler = ScopedService.GetRequiredService<FireAndForgetTaskScheduler>();
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new Probe(finish: finish.Task);
        var second = new Probe(first.Id);
        try
        {
            await scheduler.Schedule(first);
            var token = await first.Started.Task.WaitAsync(Timeout);
            scheduler.Cancel(first.Id);
            token.IsCancellationRequested.ShouldBeTrue();
            await scheduler.Schedule(second);
            await second.AssertNotStarted();
        }
        finally
        {
            finish.TrySetResult();
        }
    }

    [Fact]
    public async Task CancellingBeforeRunReleasesTheId()
    {
        var scheduler = ScopedService.GetRequiredService<FireAndForgetTaskScheduler>();
        var first = new Probe();
        var second = new Probe(first.Id);
        (await scheduler.Schedule(first, TimeSpan.FromSeconds(30))).ShouldBeTrue();
        scheduler.Cancel(first.Id);
        using var timeout = new CancellationTokenSource(Timeout);
        while (!await scheduler.Schedule(second))
            await Task.Delay(10, timeout.Token);
        await second.Started.Task.WaitAsync(timeout.Token);
        first.Started.Task.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task VirtualPrepaymentDoesNotRequireADisabledScheduler()
    {
        using var services = new ServiceCollection()
            .AddSingleton(new BackgroundJobModuleOptions { Enabled = false }).BuildServiceProvider();
        using var work = new Geex.Storage.GeexDbContext(services);
        var options = new PaymentsModuleOptions { UseVirtualTransaction = true };
        var sn = ObjectId.GenerateNewId().ToString();
        var request = new CreatePaymentRequest { RequestNo = sn, Amount = 1m, Subject = "Manual callback", BusinessOrderId = sn };
        var payment = new Payment(request, sn, options);
        var provider = new VirtualTransactionPaymentProvider(work, options);
        var result = await provider.CreatePaymentAsync(payment, payment.Channel, new PaymentCreateContext());
        result.OutTradeNo.ShouldBe(sn);
        result.PrepayId.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task VirtualCallbackUsesSeconds()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var sn = ObjectId.GenerateNewId().ToString();
        var options = new PaymentsModuleOptions { UseVirtualTransaction = true, VirtualTransactionCallbackDelaySeconds = 1 };
        var request = new CreatePaymentRequest { RequestNo = sn, Amount = 1m, Subject = "Delay", BusinessOrderId = sn };
        var payment = new Payment(request, sn, options, work);
        var provider = new VirtualTransactionPaymentProvider(work, options);
        var prepay = await provider.CreatePaymentAsync(payment, payment.Channel, new PaymentCreateContext());
        payment.MarkPaying(prepay.PrepayId, prepay.TradeNo);
        var elapsed = Stopwatch.StartNew();
        await work.SaveChanges();

        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            using var check = ScopedService.CreateScope();
            var saved = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(sn));
            if (saved!.Status == PaymentStatusEnum.Succeeded) break;
            saved.Status.ShouldBe(PaymentStatusEnum.Paying);
            await Task.Delay(30, timeout.Token);
        }
        elapsed.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(950));
    }

    [Fact]
    public async Task FailedJobRecordsHistoryWithoutSavingDirtyState()
    {
        var job = new FailingJob(ScopedService);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var previous = work.Attach(new TestJobState { JobName = nameof(FailingJob), ExecutionCount = 5 });
        await work.SaveChanges();

        await Should.ThrowAsync<InvalidOperationException>(() => job.Run(ScopedService, CancellationToken.None));

        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = reader.Query<TestJobState>().Single(x => x.Id == previous.Id);
        saved.ExecutionCount.ShouldBe(5);
        var history = reader.Query<JobExecutionHistory>().Single(x => x.JobName == nameof(FailingJob));
        history.IsSuccess.ShouldBeFalse();
        history.Message.ShouldNotBeNull().ShouldContain("failure");
        history.Message.ShouldNotContain("\n");
        history.Message.Length.ShouldBeLessThanOrEqualTo(500);
        saved.LastExecutionTime.ShouldBe(history.ExecutionEndTime);
        saved.NextExecutionTime.ShouldNotBeNull();

        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest("""
            query ($jobName: String!) {
              jobState(take: 1, filter: { jobName: { eq: $jobName } }) {
                items { executionHistories(take: 1) { items { isSuccess message } } }
              }
            }
            """, new { jobName = nameof(FailingJob) });
        var item = result["data"]!["jobState"]!["items"]![0]!["executionHistories"]!["items"]![0]!;
        item["isSuccess"]!.GetValue<bool>().ShouldBeFalse();
        item["message"]!.GetValue<string>().ShouldBe(history.Message);
    }

    [Fact]
    public async Task ConcurrentSchedulesAcceptOnlyOneUntilCompletion()
    {
        var scheduler = ScopedService.GetRequiredService<FireAndForgetTaskScheduler>();
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new Probe(finish: finish.Task);
        var attempts = Enumerable.Range(0, 32).Select(async _ =>
        {
            await ready.Task;
            return await scheduler.Schedule(job);
        }).ToArray();
        ready.SetResult();
        try
        {
            var admitted = await Task.WhenAll(attempts).WaitAsync(Timeout);
            admitted.Count(x => x).ShouldBe(1);
            await job.Started.Task.WaitAsync(Timeout);
            await job.AssertNotRepeated();
        }
        finally
        {
            finish.TrySetResult();
        }
    }

    [Fact]
    public async Task StopWaitsForScheduledRunToObserveCancellation()
    {
        using var job = new StoppingJob(ScopedService);
        using var timeout = new CancellationTokenSource(Timeout);
        await job.StartAsync(timeout.Token);
        await job.Started.Task.WaitAsync(timeout.Token);
        await job.StopAsync(timeout.Token);
        job.IsBusy.ShouldBeFalse();
        job.Stopped.ShouldBeTrue();
        job.ExecuteTask!.IsCompleted.ShouldBeTrue();
    }

    private sealed class StoppingJob(IServiceProvider sp) : CronJob<StoppingJob>(sp, "* * * * * *")
    {
        public override bool IsConcurrentAllowed => false;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Stopped { get; private set; }
        public override async Task Run(IServiceProvider provider, CancellationToken token)
        {
            Started.SetResult();
            try { await Task.Delay(System.Threading.Timeout.Infinite, token); }
            finally { Stopped = token.IsCancellationRequested; }
        }
    }

    [Fact]
    public async Task ConcurrentScheduleStartsAnotherRunAndDrainsBothOnStop()
    {
        using var job = new OverlappingJob(ScopedService);
        await job.StartAsync(CancellationToken.None);
        try
        {
            await job.Overlapped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            job.IsBusy.ShouldBeTrue();
        }
        finally
        {
            await job.StopAsync(CancellationToken.None).WaitAsync(Timeout);
        }
        job.Stopped.ShouldBeGreaterThanOrEqualTo(2);
        job.IsBusy.ShouldBeFalse();
    }

    private sealed class OverlappingJob(IServiceProvider sp) : CronJob<OverlappingJob>(sp, "* * * * * *")
    {
        private int _started;
        private int _stopped;
        public int Stopped => Volatile.Read(ref _stopped);
        public override bool IsConcurrentAllowed => true;
        public TaskCompletionSource Overlapped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task Run(IServiceProvider provider, CancellationToken token)
        {
            if (Interlocked.Increment(ref _started) == 2) Overlapped.TrySetResult();
            try { await Task.Delay(System.Threading.Timeout.Infinite, token); }
            finally { Interlocked.Increment(ref _stopped); }
        }
    }

    [Fact]
    public async Task BusyUntilLastConcurrentRunCompletes()
    {
        var job = new ConcurrentJob(ScopedService);
        var running = job.DoWork(CancellationToken.None);
        try
        {
            await job.DoWork(CancellationToken.None);
            job.IsBusy.ShouldBeTrue();
        }
        finally
        {
            job.Finish.TrySetResult();
            await running.WaitAsync(Timeout);
        }
        job.IsBusy.ShouldBeFalse();
    }

    private sealed class ConcurrentJob(IServiceProvider sp) : CronJob<ConcurrentJob>(sp, "* * * * *")
    {
        private int _runs;
        public override bool IsConcurrentAllowed => true;
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task Run(IServiceProvider sp, CancellationToken token) =>
            Interlocked.Increment(ref _runs) == 1 ? Finish.Task : Task.CompletedTask;
    }

    private sealed class FailingJob(IServiceProvider sp) : StatefulCronJob<TestJobState, FailingJob>(sp, "* * * * *")
    {
        public override bool IsConcurrentAllowed => false;

        public override Task Run(IServiceProvider serviceProvider, TestJobState jobState, CancellationToken token)
        {
            jobState.ExecutionCount++;
            throw new InvalidOperationException("failure\n" + new string('x', 1000));
        }
    }

    private sealed class Probe(string? id = null, Task? finish = null) : FireAndForgetTask<string>(id ?? ObjectId.GenerateNewId().ToString())
    {
        public override string Id => Param;
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _repeated = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task Run(CancellationToken token)
        {
            if (!Started.TrySetResult(token)) _repeated.TrySetResult();
            return finish ?? Task.CompletedTask;
        }

        public Task AssertNotStarted() => Should.ThrowAsync<TimeoutException>(() => Started.Task.WaitAsync(TimeSpan.FromMilliseconds(200)));
        public Task AssertNotRepeated() => Should.ThrowAsync<TimeoutException>(() => _repeated.Task.WaitAsync(TimeSpan.FromMilliseconds(200)));
    }
}
