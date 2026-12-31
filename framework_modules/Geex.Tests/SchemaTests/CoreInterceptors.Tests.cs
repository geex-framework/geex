using Geex.Gql;
using Geex.Gql.Types;
using HotChocolate.Execution;
using Microsoft.Extensions.Logging.Abstractions;
using Geex.Tests.SchemaTests.TestEntities;

using HotChocolate;
using HotChocolate.Types;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Geex.Tests.SchemaTests
{
    public class CoreTestMutation : MutationExtension<CoreTestMutation>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<CoreTestMutation> descriptor)
        {
            base.Configure(descriptor);
        }

        public TestEntity CoreTestDirectMutation(string arg1) => throw new NotImplementedException();
        public Lazy<TestEntity> CoreTestLazyMutation(string arg1) => throw new NotImplementedException();
        public IQueryable<TestEntity> CoreTestIQueryableMutation(string arg1) => throw new NotImplementedException();
    }

    [Collection(nameof(TestsCollection))]
    public class CoreInterceptorsTests : TestsBase
    {
        public class TestOneOfConfig
        {
            public string? CommonField { get; set; }
        }

        public class TestOneOfType1 : TestOneOfConfig
        {
            public string Type1Field { get; set; }
        }

        public class TestOneOfType2 : TestOneOfConfig
        {
            public string Type2Field { get; set; }
        }

        public CoreInterceptorsTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task LazyPropertiesShouldBeResolved()
        {
            // Arrange

            var schema = ScopedService.GetService<ISchema>();

            // Act & Assert
            schema.MutationType.Fields.TryGetField(nameof(CoreTestMutation.CoreTestLazyMutation).ToCamelCase(), out var lazyField).ShouldBeTrue();
            lazyField.ShouldNotBeNull();
            lazyField.Type.NamedType().Name.ShouldBe($"LazyOf{nameof(TestEntity)}");

            // 确认Resolver已被配置
            lazyField.Resolver.ShouldNotBeNull();
        }

        [Fact]
        public async Task QueryablePropertiesShouldBeResolved()
        {
            // Arrange

            var schema = ScopedService.GetService<ISchema>();

            // Act & Assert
            schema.MutationType.Fields.TryGetField(nameof(CoreTestMutation.CoreTestIQueryableMutation).ToCamelCase(), out var queryableField).ShouldBeTrue();
            queryableField.ShouldNotBeNull();
            (queryableField.Type as NonNullType).Type.ShouldBeOfType<ListType>();
            (((queryableField.Type as NonNullType).Type as ListType).ElementType as NonNullType).Type.TypeName().ShouldBe(nameof(TestEntity));

            // 确认Resolver已被配置
            queryableField.Resolver.ShouldNotBeNull();
        }

        [Fact]
        public async Task SpecialFieldsShouldBeIgnored()
        {
            // Arrange

            var schema = ScopedService.GetService<ISchema>();

            // Act & Assert
            var queryType = schema.QueryType;
            queryType.Fields.TryGetField("name", out var nameField).ShouldBeFalse();
            queryType.Fields.TryGetField("kind", out var kindField).ShouldBeFalse();
            queryType.Fields.TryGetField("scope", out var scopeField).ShouldBeFalse();
            queryType.Fields.TryGetField("description", out var descField).ShouldBeFalse();
            queryType.Fields.TryGetField("contextData", out var contextField).ShouldBeFalse();

            var entityType = schema.Types.FirstOrDefault(x => x.TypeName() == nameof(TestEntity));
            entityType.NamedType().As<ObjectType>().Fields.TryGetField("validate", out var entityNameField).ShouldBeFalse();
        }

        [Fact]
        public async Task OneOfConfigsShouldWork()
        {
            try
            {
                var schema = await new ServiceCollection().AddGraphQLServer()
                    .ModifyOptions(options => options.EnableOneOf = true)
                    .AddQueryType(d => d.Name("Query").Field("ready").Type<BooleanType>().Resolve(true))
                    .AddType(new InputObjectType<TestOneOfType1>(d => d.IsOneOf<TestOneOfType1, TestOneOfConfig>()))
                    .AddType(new InputObjectType<TestOneOfType2>(d => d.IsOneOf<TestOneOfType2, TestOneOfConfig>()))
                    .AddType<InputObjectType<TestOneOfConfig>>()
                    .ConfigureSchema(d => d.TryAddTypeInterceptor(new GeexTypeInterceptor(NullLogger<GeexTypeInterceptor>.Instance)))
                    .BuildSchemaAsync();

                var input = schema.Types.OfType<InputObjectType>().Single(t => t.RuntimeType == typeof(TestOneOfConfig));
                input.Fields.TryGetField("commonField", out _).ShouldBeTrue();
                input.Fields["testOneOfType1"].Type.NamedType().ShouldBeOfType<InputObjectType<TestOneOfType1>>();
                input.Fields["testOneOfType2"].Type.NamedType().ShouldBeOfType<InputObjectType<TestOneOfType2>>();
                input.Directives.Any(d => d.Type.Name == "oneOf").ShouldBeTrue();
            }
            finally
            {
                GeexTypeInterceptor.OneOfConfigs.RemoveWhere(pair => pair.Key == typeof(TestOneOfConfig));
            }
        }
    }
}
