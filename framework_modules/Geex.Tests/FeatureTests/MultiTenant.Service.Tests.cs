using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Extensions.MultiTenant.Core;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using MongoDB.Entities;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.MultiTenant;
using MongoDB.Bson;
using System.Text.Json.Nodes;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class MultiTenantServiceTests : TestsBase
    {
        public MultiTenantServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task NestedTenantScopesShouldRestoreParentCodeAndDetailAfterException()
        {
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var originalCode = current.Code;
            var originalDetail = current.Detail;
            var outer = uow.Create(new CreateTenantRequest { Code = $"outer_{ObjectId.GenerateNewId()}", Name = "Outer" });
            var inner = uow.Create(new CreateTenantRequest { Code = $"inner_{ObjectId.GenerateNewId()}", Name = "Inner" });
            await uow.SaveChanges();

            using (current.Change(outer.Code))
            {
                current.Detail.ShouldNotBeNull().Code.ShouldBe(outer.Code);
                Should.Throw<InvalidOperationException>(() =>
                {
                    using var nested = current.Change(inner.Code);
                    current.Code.ShouldBe(inner.Code);
                    current.Detail.ShouldNotBeNull().Code.ShouldBe(inner.Code);
                    throw new InvalidOperationException();
                });
                current.Code.ShouldBe(outer.Code);
                current.Detail.ShouldNotBeNull().Code.ShouldBe(outer.Code);
            }

            current.Code.ShouldBe(originalCode);
            current.Detail.ShouldBeSameAs(originalDetail);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ConcurrentTenantCreatesShouldReportDuplicateCodeAtCommit(bool initialize)
        {
            var code = $"race_{ObjectId.GenerateNewId()}";
            using var firstScope = ScopedService.CreateScope();
            using var secondScope = ScopedService.CreateScope();
            var first = firstScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var second = secondScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            first.Create(new CreateTenantRequest { Code = code, Name = "First" });
            using var actor = secondScope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var request = new CreateTenantRequest { Code = code, Name = "Second" };
            var candidate = initialize
                ? await second.Request(new ProvisionTenantRequest(request,
                    new TenantInitialization { AdminUsername = "admin", Password = "test-tenant-password" }))
                : second.Create(request);
            using var tenant = secondScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var admin = second.Query<Role>().Single(x => x.TenantCode == code && x.Code == Role.AdminCode);
            var preview = second.GetEnforcer().ReadRoleGrants(admin.Id);
            await first.SaveChanges();
            second.Query<Tenant>().Where(x => x.Code == code).ToList().Single().Id.ShouldBe(candidate.Id);
            second.GetEnforcer().ReadRoleGrants(admin.Id).Revision.ShouldBe(preview.Revision);
            var error = await Should.ThrowAsync<BusinessException>(async () => await second.SaveChanges());
            error.Message.ShouldContain("租户编码已存在");
            Assert.IsAssignableFrom<global::MongoDB.Driver.MongoException>(error.InnerException);

            using var readScope = ScopedService.CreateScope();
            var reader = readScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            reader.Query<Tenant>().Single(x => x.Code == code).Name.ShouldBe("First");
            using var current = readScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            reader.Query<Org>().Any(x => x.TenantCode == code).ShouldBeFalse();
            reader.Query<User>().Any(x => x.TenantCode == code).ShouldBeFalse();
        }

        [Fact]
        public async Task CreateTenantServiceShouldWork()
        {
            // Arrange
            var testTenantCode = $"test_tenant_{ObjectId.GenerateNewId()}";
            var testTenantName = "Test Tenant";

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await uow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();

                var request = new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = testTenantName,
                    ExternalInfo = JsonNode.Parse("{\"source\":\"test\"}")
                };

                var tenant = uow.Create(request);
                await uow.SaveChanges();

                // Assert
                tenant.ShouldNotBeNull();
                tenant.Code.ShouldBe(testTenantCode);
                tenant.Name.ShouldBe(testTenantName);
                tenant.IsEnabled.ShouldBe(true);
                tenant.ExternalInfo.ShouldNotBeNull();
            }
        }

        [Fact]
        public async Task EditTenantServiceShouldWork()
        {
            // Arrange
            var testTenantCode = $"edit_tenant_{ObjectId.GenerateNewId()}";
            var originalName = "Original Tenant";
            var updatedName = "Updated Tenant";

            // Create tenant
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();

                var createRequest = new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = originalName,
                    ExternalInfo = null
                };

                setupUow.Create(createRequest);
                await setupUow.SaveChanges();
            }

            // Act - Edit tenant
            using (var editScope = ScopedService.CreateScope())
            {
                var editUow = editScope.ServiceProvider.GetService<IUnitOfWork>();

                var editRequest = new EditTenantRequest
                {
                    Code = testTenantCode,
                    Revision = editUow.Query<Tenant>().Single(x => x.Code == testTenantCode).Revision,
                    Name = updatedName
                };

                var editedTenant = await editUow.Request(editRequest);
                await editUow.SaveChanges();

                // Assert
                editedTenant.Code.ShouldBe(testTenantCode);
                editedTenant.Name.ShouldBe(updatedName);
            }
        }

        [Fact]
        public async Task SetTenantAvailabilityShouldApplyTheSameTargetOnRetry()
        {
            var code = $"availability_{ObjectId.GenerateNewId()}";
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Create(new CreateTenantRequest { Code = code, Name = "Availability" });
            await uow.SaveChanges();

            foreach (var target in new[] { false, false, true, true })
            {
                var result = await uow.Request(new SetTenantAvailabilityRequest(code, target, TenantImpact.Read(uow, code).Version));
                await uow.SaveChanges();
                result.ShouldBe(target);

                using var read = ScopedService.CreateScope();
                var reader = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
                reader.Query<Tenant>().Single(x => x.Code == code).IsEnabled.ShouldBe(target);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task CreateTenantWithDuplicateCodeShouldThrow(bool committed)
        {
            var code = $"duplicate_{ObjectId.GenerateNewId()}";
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var first = uow.Create(new CreateTenantRequest { Code = code, Name = "First" });
            if (committed) await uow.SaveChanges();

            using var duplicate = ScopedService.CreateScope();
            var second = committed ? duplicate.ServiceProvider.GetRequiredService<IUnitOfWork>() : uow;
            var error = Should.Throw<BusinessException>(() =>
                second.Create(new CreateTenantRequest { Code = code, Name = "Second" }));
            error.ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
            error.Message.ShouldContain("租户编码已存在");
            second.Query<Tenant>().Single(x => x.Code == code).Id.ShouldBe(first.Id);
        }

        [Fact]
        public async Task EditNonExistentTenantShouldThrow()
        {
            // Arrange
            var nonExistentCode = $"nonexistent_{ObjectId.GenerateNewId()}";

            // Act & Assert
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

                var editRequest = new EditTenantRequest
                {
                    Code = nonExistentCode,
                    Name = "Updated Name"
                };

                Should.Throw<BusinessException>(async () =>
                    await uow.Request(editRequest));
            }
        }

        [Fact]
        public async Task SetAvailabilityForNonExistentTenantShouldThrow()
        {
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var request = new SetTenantAvailabilityRequest($"missing_{ObjectId.GenerateNewId()}", false, "unknown");
            var error = await Should.ThrowAsync<BusinessException>(() => uow.Request(request));
            error.ExceptionCode.ShouldBe(GeexExceptionType.NotFound.Value);
        }

        [Fact]
        public async Task CurrentTenantShouldWork()
        {
            // Arrange
            var testTenantCode = $"current_tenant_{ObjectId.GenerateNewId()}";

            // Create tenant
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();

                var request = new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = "Current Tenant Test",
                    ExternalInfo = null
                };

                setupUow.Create(request);
                await setupUow.SaveChanges();
            }

            // Act & Assert
            using (var scope = ScopedService.CreateScope())
            {
                var currentTenant = scope.ServiceProvider.GetService<ICurrentTenant>();

                var originalDetail = currentTenant.Detail;
                using (currentTenant.Change(testTenantCode))
                {
                    currentTenant.Code.ShouldBe(testTenantCode);
                    currentTenant.Detail.ShouldNotBeNull().Code.ShouldBe(testTenantCode);
                }
                currentTenant.Detail.ShouldBeSameAs(originalDetail);
            }
        }
    }
}
