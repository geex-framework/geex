using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.MultiTenant;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class IdentityRoleServiceTests : TestsBase
    {
        public IdentityRoleServiceTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task AssignmentCannotCommitAfterTheEmptyRoleIsDeleted()
        {
            using var setup = ScopedService.CreateScope();
            var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = seed.Attach(new Role("vacant_" + ObjectId.GenerateNewId()));
            var member = seed.Create(new CreateUserRequest { Username = "usr_" + ObjectId.GenerateNewId(), Password = "Test-456!" });
            await seed.SaveChanges();

            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Query<User>().Single(x => x.Id == member.Id).AssignRoles(role.Id);
            await role.DeleteAsync();
            await seed.SaveChanges();
            await Should.ThrowAsync<global::MongoDB.Entities.Exceptions.RevisionConflictException>(() => work.SaveChanges());

            using var read = ScopedService.CreateScope();
            var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            saved.Query<User>().Single(x => x.Id == member.Id).RoleIds.ShouldNotContain(role.Id);
            saved.Query<IRole>().Any(x => x.Id == role.Id).ShouldBeFalse();
        }

        [Fact]
        public async Task CreateRoleServiceShouldWork()
        {
            // Arrange
            var testRoleCode = $"testrole_{ObjectId.GenerateNewId()}";

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                
                var request = new CreateRoleRequest
                {
                    RoleCode = testRoleCode,
                    RoleName = "Test Role",
                    IsDefault = false
                };

                var role = uow.Create(request);
                await uow.SaveChanges();

                // Assert
                role.ShouldNotBeNull();
                role.Code.ShouldBe(testRoleCode);
                role.Name.ShouldBe("Test Role");
                role.IsStatic.ShouldBe(false);
                role.IsDefault.ShouldBe(false);
                role.IsEnabled.ShouldBe(true);
            }
        }

        [Fact]
        public async Task BuiltInRoleCanBecomeDefault()
        {
            var code = $"staticrole_{ObjectId.GenerateNewId()}";
            using var scope = ScopedService.CreateScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = uow.Attach(new Role(code, "Static Role", isStatic: true));
            await uow.SaveChanges();
            role.MakeDefault();
            await uow.SaveChanges();

            using var verify = ScopedService.CreateScope();
            using var current = verify.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var saved = await verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().OneAsync(role.Id);
            saved.IsDefault.ShouldBeTrue();
            saved.IsStatic.ShouldBeTrue();
        }

        [Fact]
        public async Task CreateDefaultRoleShouldWork()
        {
            // Arrange
            var testRoleCode = $"defaultrole_{ObjectId.GenerateNewId()}";

            // Act
            using (var scope = ScopedService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                
                var request = new CreateRoleRequest
                {
                    RoleCode = testRoleCode,
                    RoleName = "Default Role",
                    IsDefault = true, DefaultRoleRevision = await SuperAdminClient.ReadDefaultRoleRevision()
                };

                var role = uow.Create(request);
                await uow.SaveChanges();

                // Assert
                role.IsDefault.ShouldBe(true);
            }
        }

        [Fact]
        public async Task SetRoleAsDefaultShouldWork()
        {
            // Arrange
            var testRoleCode = $"setdefault_{ObjectId.GenerateNewId()}";
            string roleId;

            // Create role
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();
                
                var role = setupUow.Create(new CreateRoleRequest
                {
                    RoleCode = testRoleCode,
                    RoleName = "Set Default Role",
                    IsDefault = false
                });
                await setupUow.SaveChanges();
                roleId = role.Id;
            }

            // Act
            using (var setDefaultScope = ScopedService.CreateScope())
            {
                var setDefaultUow = setDefaultScope.ServiceProvider.GetService<IUnitOfWork>();
                
                setDefaultUow.Query<Role>().Single(x => x.Id == roleId).MakeDefault();
                await setDefaultUow.SaveChanges();
            }

            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var updatedRole = verifyUow.Query<IRole>().First(x => x.Id == roleId);
                updatedRole.IsDefault.ShouldBe(true);
            }
        }

        [Fact]
        public async Task SetDefaultShouldUnsetPreviousDefaultRole()
        {
            // Arrange
            var role1Code = $"role1_{ObjectId.GenerateNewId()}";
            var role2Code = $"role2_{ObjectId.GenerateNewId()}";
            string role1Id, role2Id;

            // Create roles
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();
                
                var role1 = setupUow.Create(new CreateRoleRequest
                {
                    RoleCode = role1Code,
                    RoleName = $"Role 1 {ObjectId.GenerateNewId()}",
                    IsDefault = true, DefaultRoleRevision = await SuperAdminClient.ReadDefaultRoleRevision()
                });

                var role2 = setupUow.Create(new CreateRoleRequest
                {
                    RoleCode = role2Code,
                    RoleName = $"Role 2 {ObjectId.GenerateNewId()}",
                    IsDefault = false
                });
                await setupUow.SaveChanges();
                
                role1Id = role1.Id;
                role2Id = role2.Id;
            }

            // Act
            using (var setDefaultScope = ScopedService.CreateScope())
            {
                var setDefaultUow = setDefaultScope.ServiceProvider.GetService<IUnitOfWork>();
                
                setDefaultUow.Query<Role>().Single(x => x.Id == role2Id).MakeDefault();
                await setDefaultUow.SaveChanges();
            }

            // Assert
            using (var verifyScope = ScopedService.CreateScope())
            {
                var verifyUow = verifyScope.ServiceProvider.GetService<IUnitOfWork>();
                var updatedRole1 = verifyUow.Query<IRole>().First(x => x.Id == role1Id);
                var updatedRole2 = verifyUow.Query<IRole>().First(x => x.Id == role2Id);

                updatedRole1.IsDefault.ShouldBe(false);
                updatedRole2.IsDefault.ShouldBe(true);
            }
        }

        [Fact]
        public async Task QueryRolesShouldWork()
        {
            // Arrange & Act
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();
                
                setupUow.Create(new CreateRoleRequest
                {
                    RoleCode = $"query1_{ObjectId.GenerateNewId()}",
                    RoleName = "Query Role 1",
                    IsDefault = false
                });

                setupUow.Create(new CreateRoleRequest
                {
                    RoleCode = $"query2_{ObjectId.GenerateNewId()}",
                    RoleName = "Query Role 2",
                    IsDefault = false
                });
                await setupUow.SaveChanges();

                var roles = setupUow.Query<IRole>().ToList();

                // Assert
                roles.Count.ShouldBeGreaterThanOrEqualTo(2);
            }
        }

        [Fact]
        public async Task RoleValidationShouldWork()
        {
            // Arrange
            var duplicateCode = $"duplicate_{ObjectId.GenerateNewId()}";

            // Create first role
            using (var setupScope = ScopedService.CreateScope())
            {
                var setupUow = setupScope.ServiceProvider.GetService<IUnitOfWork>();
                
                setupUow.Create(new CreateRoleRequest
                {
                    RoleCode = duplicateCode,
                    RoleName = "First Role",
                    IsDefault = false
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Try to create duplicate
            using (var duplicateScope = ScopedService.CreateScope())
            {
                var duplicateUow = duplicateScope.ServiceProvider.GetService<IUnitOfWork>();
                
                await Should.ThrowAsync<Exception>(async () =>
                {
                    duplicateUow.Create(new CreateRoleRequest
                    {
                        RoleCode = duplicateCode,
                        RoleName = "Duplicate Role",
                        IsDefault = false
                    });
                    await duplicateUow.SaveChanges();
                });
            }
        }
    }
}
