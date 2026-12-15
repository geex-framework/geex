using Geex.Extensions.BackgroundJob;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Extensions.BackgroundJob.Gql.Types;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using EasyCronJob.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class BackgroundJobServiceTests : TestsBase
    {
        public BackgroundJobServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task TestCronJobShouldBeRegistered()
        {
            // Arrange & Act
            using var scope = ScopedService.CreateScope();
            var hostedServices = scope.ServiceProvider.GetServices<IHostedService>();

            // Assert
            hostedServices.ShouldNotBeEmpty();
            hostedServices.Any(x => x.GetType().IsSubclassOf(typeof(CronJobService))).ShouldBeTrue();
        }

        [Fact]
        public async Task FireAndForgetTaskSchedulerShouldWork()
        {
            // Arrange
            var testData = $"test_data_{ObjectId.GenerateNewId()}";
            var testTask = new TestFireAndForgetTask(testData);

            // Act
            using var scope = ScopedService.CreateScope();
            var scheduler = scope.ServiceProvider.GetService<FireAndForgetTaskScheduler>();
            scheduler.ShouldNotBeNull();

            await scheduler.Schedule(testTask);

            // Give some time for the task to execute
            await Task.Delay(100);

            // Assert
            TestFireAndForgetTask.LastExecutedData.ShouldBe(testData);
        }

        [Fact]
        public async Task StatefulCronJobShouldMaintainState()
        {
            // Arrange
            var testJobState = new TestJobState { JobName = nameof(TestStatefulCronJob1) };
            string jobId;

            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                uow.Attach(testJobState);
                testJobState.ExecutionCount = 5;
                await uow.SaveChanges();
                jobId = testJobState.Id;
            }

            // Act
            var testJob = new TestStatefulCronJob1(RootService, "* * * * * *");
            await testJob.DoWork(CancellationToken.None);
            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var updatedState = verifyUow.Query<TestJobState>().FirstOrDefault(x => x.Id == jobId);
                updatedState.ShouldNotBeNull();
                updatedState.ExecutionCount.ShouldBe(6);
                updatedState.LastExecutionTime.ShouldNotBeNull();
                updatedState.NextExecutionTime.ShouldNotBeNull();

                var history = verifyUow.Query<JobExecutionHistory>().Single(x => x.JobName == nameof(TestStatefulCronJob1));
                history.JobGroup.ShouldBe(typeof(TestStatefulCronJob1).Namespace);
                history.IsSuccess.ShouldBeTrue();
            }
        }

        [Fact]
        public async Task CronJobShouldHandleExceptions()
        {
            // Arrange
            var testJob = new TestExceptionCronJob(ScopedService, "* * * * *");

            // Act & Assert - Should not throw
            await testJob.DoWork(CancellationToken.None);

            // Verify the exception was handled
            TestExceptionCronJob.ExceptionHandled.ShouldBeTrue();
            var failure = await DB.Collection<JobExecutionHistory>().Find(x => x.JobName == nameof(TestExceptionCronJob)).SingleAsync();
            failure.IsSuccess.ShouldBeFalse();
            failure.ExecutionEndTime.ShouldNotBeNull();
            failure.Message.ShouldNotBeNull();
            failure.Message.ShouldStartWith("InvalidOperationException: Test exception ");
            failure.Message.Length.ShouldBe(500);
            failure.Message.ShouldNotContain("\r");
            failure.Message.ShouldNotContain("\n");
        }

        [Fact]
        public async Task PlainCronJobKeepsNewestTwoHundredHistoryRowsWithoutCreatingJobState()
        {
            const string jobName = nameof(HistoryRetentionCronJob);
            var start = DateTimeOffset.UtcNow.AddDays(-3);
            var seeded = Enumerable.Range(0, 211).Select(_ => new JobExecutionHistory
            {
                JobName = jobName,
                JobGroup = "Old fixture value removed below",
                ExecutionStartTime = start,
                ExecutionEndTime = start.AddSeconds(1),
                IsSuccess = true
            }).ToArray();
            const string otherJob = jobName + "_other";
            using (var scope = RootService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                foreach (var row in seeded) uow.Attach(row);
                uow.Attach(new JobExecutionHistory { JobName = otherJob, ExecutionStartTime = start, IsSuccess = true });
                await uow.SaveChanges();
            }

            var collection = DB.Collection<JobExecutionHistory>();
            var legacyRows = await collection.UpdateManyAsync(x => x.JobName == jobName,
                Builders<JobExecutionHistory>.Update.Unset(x => x.JobGroup));
            legacyRows.ModifiedCount.ShouldBe(211L);

            var job = new HistoryRetentionCronJob(RootService);
            await job.DoWork(CancellationToken.None);

            var history = await collection.Find(x => x.JobName == jobName).ToListAsync();
            history.Count.ShouldBe(200);
            var current = history.Single(x => x.ExecutionStartTime > start);
            current.JobGroup.ShouldBe(typeof(HistoryRetentionCronJob).Namespace);
            current.IsSuccess.ShouldBeTrue();
            current.ExecutionEndTime.ShouldNotBeNull();
            current.ExecutionEndTime.Value.ShouldBeGreaterThanOrEqualTo(current.ExecutionStartTime);
            var retained = history.Where(x => x.Id != current.Id).ToArray();
            retained.Select(x => x.Id).OrderByDescending(x => x, StringComparer.Ordinal)
                .ShouldBe(seeded.Select(x => x.Id).OrderByDescending(x => x, StringComparer.Ordinal).Take(199));
            retained.ShouldAllBe(x => x.JobGroup == null);
            (await collection.CountDocumentsAsync(x => x.JobName == otherJob)).ShouldBe(1L);
            (await DB.Collection<JobState>().CountDocumentsAsync(x => x.JobName == jobName)).ShouldBe(0L);
        }

        [Fact]
        public async Task ScheduledCronJobContinuesAfterAFailedExecution()
        {
            var job = new RecurringHistoryCronJob(RootService);
            using var quit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                await job.StartAsync(quit.Token);
                using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                var collection = DB.Collection<JobExecutionHistory>();
                while (true)
                {
                    var history = await collection.Find(x => x.JobName == nameof(RecurringHistoryCronJob))
                        .SortBy(x => x.ExecutionStartTime).Limit(2).ToListAsync(quit.Token);
                    if (history.Count == 2)
                    {
                        history[0].IsSuccess.ShouldBeFalse();
                        history[0].Message.ShouldContain("Scheduled failure");
                        history[1].IsSuccess.ShouldBeTrue();
                        history.ShouldAllBe(x => x.JobGroup == typeof(RecurringHistoryCronJob).Namespace);
                        break;
                    }
                    await poll.WaitForNextTickAsync(quit.Token);
                }
            }
            finally
            {
                await quit.CancelAsync();
                await job.StopAsync(CancellationToken.None);
            }
        }

        [Fact]
        public async Task ConcurrentCronJobShouldAllowMultipleExecutions()
        {
            // Arrange
            var testJob = new TestConcurrentCronJob(ScopedService, "* * * * *");

            // Act
            var task1 = testJob.DoWork(CancellationToken.None);
            var task2 = testJob.DoWork(CancellationToken.None);

            await Task.WhenAll(task1, task2);

            // Assert
            TestConcurrentCronJob.ExecutionCount.ShouldBeGreaterThanOrEqualTo(2);
        }

        [Fact]
        public async Task NonConcurrentCronJobShouldBlockSecondExecution()
        {
            // Arrange
            var testJob = new TestNonConcurrentCronJob(ScopedService, "* * * * *");

            // Act
            var task1 = Task.Run(() => testJob.DoWork(CancellationToken.None));
            await Task.Delay(50); // Ensure first task starts
            var task2 = Task.Run(() => testJob.DoWork(CancellationToken.None));

            await Task.WhenAll(task1, task2);

            // Assert - Second execution should be skipped
            TestNonConcurrentCronJob.ExecutionCount.ShouldBe(1);
        }

        [Fact]
        public async Task FireAndForgetTaskWithSameIdShouldNotScheduleTwice()
        {
            // Arrange
            TestFireAndForgetTaskWithId.ExecutionCount = 0;
            var taskId = ObjectId.GenerateNewId().ToString();
            var task1 = new TestFireAndForgetTaskWithId(taskId, "data1");
            var task2 = new TestFireAndForgetTaskWithId(taskId, "data2");

            using var scope = ScopedService.CreateScope();
            var scheduler = scope.ServiceProvider.GetService<FireAndForgetTaskScheduler>();

            // Act
            await scheduler.Schedule(task1);
            await Task.Delay(100);
            await scheduler.Schedule(task2); // Should be ignored

            // Assert - Only first task should execute
            TestFireAndForgetTaskWithId.ExecutionCount.ShouldBe(1);
            TestFireAndForgetTaskWithId.LastExecutedData.ShouldBe("data1");
        }

        [Fact]
        public async Task FireAndForgetTaskCanBeCancelled()
        {
            // Arrange
            var taskId = ObjectId.GenerateNewId().ToString();
            var task = new TestLongRunningFireAndForgetTask(taskId);

            using var scope = ScopedService.CreateScope();
            var scheduler = scope.ServiceProvider.GetService<FireAndForgetTaskScheduler>();

            // Act
            await scheduler.Schedule(task);
            await Task.Delay(50); // Let it start
            scheduler.Cancel(taskId);
            await Task.Delay(200); // Wait for cancellation

            // Assert
            TestLongRunningFireAndForgetTask.WasCancelled.ShouldBeTrue();
        }
    }

    // Test helper classes
    public class TestFireAndForgetTask : FireAndForgetTask<string>
    {
        public static string LastExecutedData { get; set; }

        public TestFireAndForgetTask(string param) : base(param)
        {
        }

        public override async Task Run(CancellationToken token)
        {
            await Task.Delay(50, token);
            LastExecutedData = Param;
        }
    }

    public class TestFireAndForgetTaskWithId : FireAndForgetTask<string>
    {
        public static int ExecutionCount { get; set; }
        public static string LastExecutedData { get; set; }

        public TestFireAndForgetTaskWithId(string id, string param) : base(param)
        {
            Id = id;
        }

        public override string Id { get; }

        public override async Task Run(CancellationToken token)
        {
            ExecutionCount++;
            LastExecutedData = Param;
            await Task.Delay(1000, token);
        }
    }

    public class TestLongRunningFireAndForgetTask : FireAndForgetTask<string>
    {
        public static bool WasCancelled { get; set; }

        public TestLongRunningFireAndForgetTask(string id) : base("")
        {
            Id = id;
        }

        public override string Id { get; }

        public override async Task Run(CancellationToken token)
        {
            try
            {
                await Task.Delay(10000, token); // Long running task
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }
        }
    }

    internal sealed class HistoryRetentionCronJob(IServiceProvider provider) : CronJob<HistoryRetentionCronJob>(provider, "* * * * * *")
    {
        public override bool IsConcurrentAllowed => false;
    }

    internal sealed class RecurringHistoryCronJob(IServiceProvider provider) : CronJob<RecurringHistoryCronJob>(provider, "* * * * * *")
    {
        private int _attempts;

        public override bool IsConcurrentAllowed => false;

        public override Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _attempts) == 1)
            {
                throw new InvalidOperationException("Scheduled failure");
            }
            return Task.CompletedTask;
        }
    }

    public class TestJobState : JobState
    {
        public int ExecutionCount { get; set; }
    }

    public class TestStatefulCronJob : StatefulCronJob<TestJobState, TestStatefulCronJob>
    {
        public TestStatefulCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => false;

        public override async Task Run(IServiceProvider serviceProvider, TestJobState jobState, CancellationToken cancellationToken)
        {
            await Task.Delay(10, cancellationToken);
            jobState.ExecutionCount++;
        }
    }
    public class TestStatefulCronJob1 : StatefulCronJob<TestJobState, TestStatefulCronJob1>
    {
        public TestStatefulCronJob1(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => false;

        public override async Task Run(IServiceProvider serviceProvider, TestJobState jobState, CancellationToken cancellationToken)
        {
            await Task.Delay(10, cancellationToken);
            jobState.ExecutionCount++;
        }
    }

    public class TestExceptionCronJob : CronJob<TestExceptionCronJob>
    {
        public static bool ExceptionHandled { get; set; }

        public TestExceptionCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => false;

        public override async Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            await Task.Delay(10, cancellationToken);
            throw new InvalidOperationException("Test exception\r\n" + new string('x', 600));
        }

        protected override async Task OnException(Exception exception)
        {
            ExceptionHandled = true;
            await base.OnException(exception);
        }
    }

    public class TestConcurrentCronJob : CronJob<TestConcurrentCronJob>
    {
        public static int ExecutionCount;

        public TestConcurrentCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => true;

        public override async Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            await Task.Delay(100, cancellationToken);
            Interlocked.Increment(ref ExecutionCount);
        }
    }

    public class TestNonConcurrentCronJob : CronJob<TestNonConcurrentCronJob>
    {
        public static int ExecutionCount;

        public TestNonConcurrentCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => false;

        public override async Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            await Task.Delay(200, cancellationToken);
            Interlocked.Increment(ref ExecutionCount);
        }
    }
}
