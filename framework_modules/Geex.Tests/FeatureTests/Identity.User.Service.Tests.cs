using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.Accounting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using MongoDB.Entities;
using Geex.Extensions.Identity.Core.Entities;
using Geex.MultiTenant;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class IdentityUserServiceTests : TestsBase
    {
        public IdentityUserServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PhoneRegistrationPreservesOptionalContactEmail(bool includeEmail)
        {
            var phone = $"139{Random.Shared.Next(10000000, 100000000)}";
            var email = includeEmail ? $"{phone}@example.org" : null;
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var captcha = await uow.Request(new SendCaptchaRequest
                {
                    CaptchaProvider = CaptchaProvider.Sms,
                    Purpose = CaptchaPurpose.Register,
                    SmsCaptchaPhoneNumber = phone,
                });
                var session = await uow.Request(new RegisterUserRequest
                {
                    Username = phone,
                    PhoneNumber = phone,
                    Password = "Password123!".ToMd5(),
                    Email = email,
                    CaptchaKey = captcha.Key,
                    CaptchaCode = captcha.Code,
                });
                await uow.SaveChanges();
                session.Token.ShouldNotBeNullOrWhiteSpace();
            }

            using var verify = ScopedService.CreateScope();
            var user = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Username == phone);
            user.Email.ShouldBe(email);
            user.PhoneNumber.ShouldBe(phone);
            user.IsEnable.ShouldBeTrue();
        }

        [Fact]
        public async Task CreatingAnAccountWithOnlyAUsernameLeavesContactInformationEmpty()
        {
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = uow.Create(new CreateUserRequest
            {
                Username = $"local_{ObjectId.GenerateNewId()}",
                Password = "Password123!".ToMd5(),
            });
            user.Email.ShouldBeNull();
            user.PhoneNumber.ShouldBeNull();
        }

        [Fact]
        public async Task CreateUserServiceShouldWork()
        {
            // Arrange
            var testUsername = $"testuser_{ObjectId.GenerateNewId()}";
            var password = "Password123!".ToMd5();

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await uow.DbContext.Query<User>().Where(x => x.PhoneNumber == "15555555556").DeleteAsync();

                var request = new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = password,
                    Nickname = "Test User",
                    PhoneNumber = "15555555556",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                };

                var user = uow.Create(request);
                await uow.SaveChanges();

                // Assert
                user.ShouldNotBeNull();
                user.Username.ShouldBe(testUsername);
                user.Email.ShouldBe($"{testUsername}@test.com");
                user.Nickname.ShouldBe("Test User");
                user.IsEnable.ShouldBe(true);
                user.CheckPassword(password).ShouldBeTrue();
            }
        }

        [Fact]
        public async Task PasswordHashingShouldWork()
        {
            // Arrange
            var digest = "Password123!".ToMd5().ToLowerInvariant();
            var testUsername = $"hashtest_{ObjectId.GenerateNewId()}";

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var passwordHasher = scope.ServiceProvider.GetService<IPasswordHasher<IUser>>();

                var request = new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = digest,
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                };

                var user = uow.Create(request);
                await uow.SaveChanges();

                // Assert
                (user as User).Password.ShouldNotBe(digest);
                user.CheckPassword(digest).ShouldBeTrue();
                user.CheckPassword(digest.ToUpperInvariant()).ShouldBeTrue();
                user.CheckPassword("different".ToMd5()).ShouldBeFalse();
                var verificationResult = passwordHasher.VerifyHashedPassword(user, (user as User).Password, digest.ToUpperInvariant());
                verificationResult.ShouldNotBe(PasswordVerificationResult.Failed);
            }
        }

        [Fact]
        public async Task CheckPasswordShouldWork()
        {
            // Arrange
            var password = "Password123!".ToMd5();
            var testUsername = $"checkpwd_{ObjectId.GenerateNewId()}";

            // Act & Assert
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

                var user = uow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = password,
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await uow.SaveChanges();

                user.CheckPassword(password).ShouldBe(true);
                user.CheckPassword("WrongPassword").ShouldBe(false);
            }
        }

        [Fact]
        public async Task ChangePasswordServiceShouldWork()
        {
            // Arrange
            var originalPassword = "Password123!".ToMd5();
            var newPassword = "NewPassword123!".ToMd5();
            var testUsername = $"changepwd_{ObjectId.GenerateNewId()}";

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

                var user = uow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = originalPassword,
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await uow.SaveChanges();

                user.ChangePassword(originalPassword, newPassword);
                await uow.SaveChanges();

                // Assert
                user.CheckPassword(newPassword).ShouldBe(true);
                user.CheckPassword(originalPassword).ShouldBe(false);
            }
        }

        [Fact]
        public async Task ChangePasswordWithInvalidOriginShouldThrow()
        {
            // Arrange
            var testUsername = $"invalidpwd_{ObjectId.GenerateNewId()}";

            // Act & Assert
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

                var user = uow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = "Password123!".ToMd5(),
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await uow.SaveChanges();

                Should.Throw<BusinessException>(() =>
                    user.ChangePassword("WrongPassword".ToMd5(), "NewPassword123!".ToMd5()));
            }
        }

        [Fact]
        public async Task EditUserServiceShouldWork()
        {
            // Arrange
            var testUsername = $"edituser_{ObjectId.GenerateNewId()}";
            var uniquePhoneNumber = $"155{System.Random.Shared.Next(10000000, 100000000)}";
            string userId;

            // Create user
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();

                var user = setupUow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = "Password123!".ToMd5(),
                    Nickname = "Original Nickname",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await setupUow.SaveChanges();
                userId = user.Id;
            }

            // Act - Edit user
            using (var editScope = ScopedService.CreateScope())
            {
                var editUow = editScope.ServiceProvider.GetService<IUnitOfWork>();

                var editRequest = new EditUserRequest
                {
                    Id = userId,
                    Revision = editUow.Query<IUser>().Single(x => x.Id == userId).Revision,
                    Nickname = "Updated Nickname",
                    Email = $"{testUsername}.updated@test.com",
                    PhoneNumber = uniquePhoneNumber,
                    IsEnable = false
                };

                var editedUser = await editUow.Request(editRequest);
                await editUow.SaveChanges();

                // Assert
                editedUser.Nickname.ShouldBe("Updated Nickname");
                editedUser.Email.ShouldBe($"{testUsername}.updated@test.com");
                editedUser.PhoneNumber.ShouldBe(uniquePhoneNumber);
                editedUser.IsEnable.ShouldBe(false);
            }
        }

        [Fact]
        public async Task DeleteUserRejectsChangesMadeAfterReview()
        {
            var seed = ScopedService.GetRequiredService<IUnitOfWork>();
            var user = seed.Create(new CreateUserRequest
            {
                Username = "review_" + ObjectId.GenerateNewId(), Password = "Local-test-1"
            });
            await seed.SaveChanges();
            var reviewed = new RevisionTarget(user.Id, user.Revision);
            await user.EditAsync(new EditUserRequest { Id = user.Id, Revision = user.Revision, Nickname = "已改名" });
            await seed.SaveChanges();

            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var failure = await Record.ExceptionAsync(() => work.DeleteReviewedAsync<User>([reviewed]));
            await work.SaveChanges();

            using var read = RootService.CreateScope();
            var users = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
            users.Single(x => x.Id == reviewed.Id).Nickname.ShouldBe("已改名");
            Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.RevisionChanged);
        }

        [Fact]
        public async Task DeleteUserServiceShouldWork()
        {
            // Arrange
            var testUsername = $"deleteuser_{ObjectId.GenerateNewId()}";
            RevisionTarget target;

            // Create user
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();

                var user = setupUow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = "Password123!",
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await setupUow.SaveChanges();
                target = new RevisionTarget(user.Id, user.Revision);
            }

            // Act - Delete user
            bool result;
            using (var deleteScope = ScopedService.CreateScope())
            {
                var deleteUow = deleteScope.ServiceProvider.GetService<IUnitOfWork>();

                result = await deleteUow.DeleteReviewedAsync<User>([target]);
                await deleteUow.SaveChanges();
            }

            // Assert
            result.ShouldBe(true);
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var deletedUser = verifyUow.Query<IUser>().FirstOrDefault(x => x.Id == target.Id);
                deletedUser.ShouldBeNull();
            }
        }

        [Fact]
        public async Task ResetUserPasswordServiceShouldWork()
        {
            // Arrange
            var testUsername = $"resetpwd_{ObjectId.GenerateNewId()}";
            var newPassword = "ResetPassword123!";
            string userId;

            // Create user
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();

                var user = setupUow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = "Password123!",
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await setupUow.SaveChanges();
                userId = user.Id;
            }

            // Act
            using (var resetScope = ScopedService.CreateScope())
            {
                var resetUow = resetScope.ServiceProvider.GetService<IUnitOfWork>();

                var resetRequest = new ResetUserPasswordRequest
                {
                    UserId = userId,
                    Password = newPassword
                };

                var resetUser = await resetUow.Request(resetRequest);
                await resetUow.SaveChanges();

                // Assert
                resetUser.CheckPassword(newPassword).ShouldBe(true);
            }
        }

        [Fact]
        public async Task SetPasswordShouldWork()
        {
            // Arrange
            var testUsername = $"setpwd_{ObjectId.GenerateNewId()}";
            var newPassword = "NewTestPassword123!";

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

                var user = uow.Create(new CreateUserRequest
                {
                    Username = testUsername,
                    Email = $"{testUsername}@test.com",
                    Password = "Password123!",
                    Nickname = "Test User",
                    IsEnable = true,
                    RoleIds = new List<string>(),
                    Organizations = []
                });
                await uow.SaveChanges();

                user.SetPassword(newPassword);
                await uow.SaveChanges();

                // Assert
                (user as User).Password.ShouldNotBe(newPassword);
                user.CheckPassword(newPassword).ShouldBe(true);
            }
        }

        [Fact]
        public async Task SetTenant_WhenTenantCodeIsEmpty_ShouldAssignTenant()
        {
            var testUsername = $"settenant_{ObjectId.GenerateNewId()}";
            var tenantCode = "default";

            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

            var user = uow.Create(new CreateUserRequest
            {
                Username = testUsername,
                Email = $"{testUsername}@test.com",
                Password = "Password123!".ToMd5(),
                Nickname = "Test User",
                IsEnable = true,
                RoleIds = new List<string>(),
                Organizations = []
            });
            user.TenantCode = "";
            user.SetTenant(tenantCode);

            user.TenantCode.ShouldBe(tenantCode);
        }

        [Fact]
        public async Task SetTenant_WhenUserIsSuperAdmin_ShouldSkip()
        {
            using var scope = ScopedService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.DbContext.DisableDataFilters(typeof(ITenantFilteredEntity));

            var superAdmin = uow.Query<User>().First(x => x.Id == GeexConstants.SuperAdminId);
            var originalTenantCode = superAdmin.TenantCode;
            superAdmin.SetTenant("default");

            superAdmin.TenantCode.ShouldBe(originalTenantCode);
        }

        private sealed class DeactivationClock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2090, 1, 2, 0, 0, 0, TimeSpan.FromHours(8));
        }

        [Fact]
        public async Task ScheduledDeactivationRollsBackBeforeCommitAndRetriesInANewScope()
        {
            static UserDeactivationService Service(IUnitOfWork work) =>
                new(work, new DeactivationClock(), new UserChangeHistory(work));

            var seed = ScopedService.GetRequiredService<IUnitOfWork>();
            var user = seed.Create(new CreateUserRequest
            {
                Username = "due_" + ObjectId.GenerateNewId(), Password = "Initial-1!".ToMd5(), DeactivationDate = "2090-01-01"
            });
            await seed.SaveChanges();
            using var client = UserClient(user.Username);
            var id = user.Id;

            using (var scope = RootService.CreateScope())
            {
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var failure = new InvalidOperationException("Failure after saving the deactivation.");
                work.PostSaveChanges += () => Task.FromException(failure);
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Service(work).DeactivateDueUser(id, default));
                Assert.Same(failure, error);
                Assert.False(work.DbContext.Session.IsInTransaction);
                Assert.False(work.DbContext.IsInExplicitTransaction);
            }

            using (var scope = RootService.CreateScope())
            {
                var reader = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var saved = reader.Query<User>().Single(x => x.Id == id);
                Assert.True(saved.IsEnable);
                Assert.Equal("2090-01-01", saved.DeactivationDate);
                Assert.True(reader.Query<UserSession>().Any(x => x.UserId == id));
                Assert.False(reader.Query<UserChangeRecord>().Any(x => x.UserId == id));
            }
            using (var scope = RootService.CreateScope())
                Assert.True(await Service(scope.ServiceProvider.GetRequiredService<IUnitOfWork>()).DeactivateDueUser(id, default));

            using var check = RootService.CreateScope();
            var committed = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var disabled = committed.Query<User>().Single(x => x.Id == id);
            Assert.False(disabled.IsEnable);
            Assert.Null(disabled.DeactivationAt);
            Assert.False(committed.Query<UserSession>().Any(x => x.UserId == id));
            Assert.Equal("定时取消激活", committed.Query<UserChangeRecord>().Single(x => x.UserId == id).Source);
        }

        [Fact]
        public async Task ScheduledDeactivationWorksWithoutTenantServices()
        {
            async Task<string> Schedule(string tenant)
            {
                using var scope = RootService.CreateScope();
                using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var user = work.Create(new CreateUserRequest
                {
                    Username = "due_" + ObjectId.GenerateNewId(), Password = "Initial-1!".ToMd5(), DeactivationDate = "2090-01-01"
                });
                await work.SaveChanges();
                return user.Id;
            }

            var hostId = await Schedule("");
            var tenant = "tenant_" + ObjectId.GenerateNewId();
            var foreignId = await Schedule(tenant);
            // Use the real test database and services, but expose no tenant resolver to the job.
            using var services = new ServiceCollection()
                .AddLogging()
                .AddSingleton<TimeProvider>(new DeactivationClock())
                .AddScoped(_ => RootService.CreateScope())
                .AddScoped(sp => sp.GetRequiredService<IServiceScope>().ServiceProvider.GetRequiredService<IUnitOfWork>())
                .AddScoped<UserChangeHistory>()
                .AddScoped<UserDeactivationService>()
                .BuildServiceProvider();
            using var job = new UserDeactivationJob(services, "* * * * *");
            await job.Run(services, default);

            using var read = RootService.CreateScope();
            var reader = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var host = reader.Query<User>().Single(x => x.Id == hostId);
            var history = reader.Query<UserChangeRecord>().Where(x => x.UserId == hostId).Select(x => x.Source).ToList();
            // pims 宿主放行全部：宿主上下文可读到其他租户用户。
            reader.Query<User>().Any(x => x.Id == foreignId).ShouldBeTrue();
            using var current = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var foreign = reader.Query<User>().Single(x => x.Id == foreignId);
            await TestExtensions.WriteBusinessEvidence(nameof(ScheduledDeactivationWorksWithoutTenantServices),
                new { hostId, foreignId, host.IsEnable, host.DeactivationAt, foreignEnabled = foreign.IsEnable, history });
            host.IsEnable.ShouldBeFalse();
            host.DeactivationAt.ShouldBeNull();
            history.ShouldBe(["定时取消激活"]);
            foreign.IsEnable.ShouldBeTrue();
            foreign.DeactivationDate.ShouldBe("2090-01-01");
        }
    }
}
