using Geex.Gql.Types;
using Geex.Tests.SchemaTests.TestEntities;

using HotChocolate;
using HotChocolate.Authorization;
using HotChocolate.Types;

using Microsoft.Extensions.DependencyInjection;

using MongoDB.Bson;

using Shouldly;

namespace Geex.Tests.SchemaTests
{
    public class AuthTestQuery : QueryExtension<AuthTestQuery>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<AuthTestQuery> descriptor)
        {
            base.Configure(descriptor);
        }

        public AuthTestEntity AuthTestQueryField(string id) => new AuthTestEntity()
        {
            Id = ObjectId.GenerateNewId().ToString()
        };
    }
    public class AuthTestMutation : MutationExtension<AuthTestMutation>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<AuthTestMutation> descriptor)
        {
            base.Configure(descriptor);
        }

        public bool AuthTestMutationField(string name) => true;
    }
    [Collection(nameof(TestsCollection))]
    public class AuthorizationTypeInterceptorTests : TestsBase
    {
        public AuthorizationTypeInterceptorTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Theory]
        [InlineData(nameof(Query), "authTestQueryField", "*_query_authTestQueryField")]
        [InlineData(nameof(Mutation), "authTestMutationField", "*_mutation_authTestMutationField")]
        [InlineData(nameof(AuthTestEntity), "authorizedField", "*_authTestEntity_authorizedField")]
        [InlineData(nameof(Mutation), "deleteUser", "*_mutation_deleteUser")]
        public void ImplicitPolicyUsesTheNativeAuthorizationDirective(string typeName, string fieldName, string policy)
        {
            var schema = ScopedService.GetRequiredService<ISchema>();
            var field = schema.GetType<ObjectType>(typeName).Fields.Single(f => f.Name == fieldName);
            var directive = Assert.Single(field.Directives.Where(d => d.Type.Name == "authorize"));
            directive.AsValue<AuthorizeDirective>().Policy.ShouldBe(policy);
        }

        [Fact]
        public void SpecialFieldsShouldNotBeAuthorized()
        {
            // Arrange

            var schema = ScopedService.GetService<ISchema>();

            // Get test aggregate type
            var aggregateType = schema.GetType<ObjectType>(nameof(AuthTestEntity));
            aggregateType.ShouldNotBeNull();

            // Common fields that should not get automatic authorization
            var commonFields = new[] { "id", "createdOn", "updatedOn" };

            foreach (var commonField in commonFields)
            {
                if (aggregateType.Fields.TryGetField(commonField, out var field))
                {
                    // Common fields should typically not have authorize directives
                    field.Directives.Any(d => d.Type.Name == "authorize").ShouldBeFalse();
                }
            }
        }
    }
}
