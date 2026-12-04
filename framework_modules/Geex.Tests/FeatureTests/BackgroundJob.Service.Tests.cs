using Geex.Extensions.BackgroundJob;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Extensions.BackgroundJob.Gql.Types;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using EasyCronJob.Abstractions;
using MongoDB.Bson;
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
            var testJob = new TestStatefulCronJob1(ScopedService.CreateScope().ServiceProvider, "* * * * * *");
            await testJob.DoWork(CancellationToken.None);
            await Task.Delay(1111);
            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var updatedState = verifyUow.Query<TestJobState>().FirstOrDefault(x => x.Id == jobId);
                updatedState.ShouldNotBeNull();
                updatedState.ExecutionCount.ShouldBe(6);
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
        }

        [Fact]
        public async Task CronJobShouldKeepSchedulingAfterException()
        {
            // Arrange - Run 每次必抛异常的 Job，挂到真实调度循环（每秒一跳）
            var testJob = new TestExceptionCronJob(ScopedService, "* * * * * *");
            TestExceptionCronJob.RunCount = 0;

            // Act
            await testJob.StartAsync(CancellationToken.None);
            try
            {
                await Task.Delay(2600);
            }
            finally
            {
                await testJob.StopAsync(CancellationToken.None);
            }

            // Assert - 异常被记录后调度循环仍继续：≥2 次执行说明异常后的下一跳照常触发
            TestExceptionCronJob.RunCount.ShouldBeGreaterThanOrEqualTo(2);
        }

        [Fact]
        public async Task CronJobFailureShouldRecordExecutionHistory()
        {
            // Arrange
            var testJob = new TestExceptionCronJob(ScopedService, "* * * * *");

            // Act
            await testJob.DoWork(CancellationToken.None);

            // Assert - 失败执行由基类统一记录：IsSuccess=false、Message 含异常、JobGroup 为实现类命名空间
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
            var history = uow.Query<JobExecutionHistory>()
                .Where(x => x.JobName == nameof(TestExceptionCronJob))
                .OrderByDescending(x => x.ExecutionStartTime)
                .FirstOrDefault();
            history.ShouldNotBeNull();
            history.IsSuccess.ShouldBeFalse();
            history.JobGroup.ShouldBe(typeof(TestExceptionCronJob).Namespace);
            history.Message.ShouldNotBeNull();
            history.Message.ShouldContain("Test exception");
        }

        [Fact]
        public async Task ExecutionHistoryShouldBeTrimmedToLatest200()
        {
            // Arrange - 预置 210 条历史
            var jobName = nameof(TestTrimCronJob);
            var baseTime = DateTimeOffset.Now.AddHours(-1);
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                uow.Attach(Enumerable.Range(0, 210).Select(i => new JobExecutionHistory
                {
                    JobName = jobName,
                    ExecutionStartTime = baseTime.AddSeconds(i),
                    ExecutionEndTime = baseTime.AddSeconds(i),
                    IsSuccess = true,
                }));
                await uow.SaveChanges();
            }

            // Act - 执行一次（基类再写 1 条并触发裁剪）
            var testJob = new TestTrimCronJob(ScopedService, "* * * * *");
            await testJob.DoWork(CancellationToken.None);

            // Assert - 仅保留最近 200 条：最旧 11 条被裁掉，新记录保留
            using var verifyScope = ScopedService.CreateScope();
            var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
            var remaining = verifyUow.Query<JobExecutionHistory>().Where(x => x.JobName == jobName).ToList();
            remaining.Count.ShouldBe(200);
            remaining.Count(x => x.ExecutionStartTime < baseTime.AddSeconds(10).AddMilliseconds(500)).ShouldBe(0);
            remaining.Count(x => x.ExecutionStartTime < baseTime.AddMinutes(30)).ShouldBe(199);
            remaining.Any(x => x.IsSuccess && x.JobGroup == typeof(TestTrimCronJob).Namespace).ShouldBeTrue();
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
        public static int RunCount;

        public TestExceptionCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => false;

        public override async Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref RunCount);
            await Task.Delay(10, cancellationToken);
            throw new InvalidOperationException("Test exception");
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

    public class TestTrimCronJob : CronJob<TestTrimCronJob>
    {
        public TestTrimCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
        {
        }

        public override bool IsConcurrentAllowed => false;

        public override async Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            await Task.Delay(1, cancellationToken);
        }
    }
}
