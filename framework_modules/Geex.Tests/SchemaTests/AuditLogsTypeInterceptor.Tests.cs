using Geex.Extensions.AuditLogs;
using Geex.Gql.Types;
using Geex.Gql;
using Geex.Storage;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Types;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Geex.Tests.SchemaTests
{
    public class AuditInheritedDeleteEntity : Entity<AuditInheritedDeleteEntity>;

    public class AuditLogTestMutation : MutationExtension<AuditLogTestMutation>, IHasDeleteMutation<AuditInheritedDeleteEntity>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<AuditLogTestMutation> descriptor)
        {
            descriptor.AuditFieldsImplicitly();
            base.Configure(descriptor);
        }

        public bool AuditLogTestMutationField(string arg1) => throw new NotImplementedException();
    }
    [Collection(nameof(TestsCollection))]
    public class AuditLogsTypeInterceptorTests : TestsBase
    {
        [Fact]
        public void CaptchaAndFederatedLoginCodesAreProtectedInAuditPayloads()
        {
            var doc = Utf8GraphQLParser.Parse("""
                mutation Login($ticket: String!) {
                  federateAuthenticate(request: {code: $ticket}) { token }
                  generateCaptcha(request: {purpose: PASSWORD_LOGIN}) { key }
                }
                """);
            var log = new GraphQlLogData(doc, doc.Definitions.OfType<OperationDefinitionNode>().Single(), ScopedService.GetRequiredService<ISchema>().MutationType);
            Assert.DoesNotContain("sentinel", log.ProtectJson("""{"ticket":"sentinel-ticket"}"""));
            var captcha = log.ProtectJson("""{"Key":"sentinel-key","Code":"sentinel-value","Purpose":"PasswordLogin"}""");
            Assert.DoesNotContain("sentinel", captcha);
            Assert.Contains("PasswordLogin", captcha);
        }

        [Theory]
        [InlineData("resolveLogin")]
        [InlineData("linkLogin")]
        [InlineData("registerAndLinkLogin")]
        [InlineData("federateAuthenticate")]
        [InlineData("generateCaptcha")]
        [InlineData("createTenant")]
        public void LogFieldsFollowTheRegisteredMutation(string name)
        {
            var root = ScopedService.GetRequiredService<ISchema>().MutationType!;
            var document = Utf8GraphQLParser.Parse($$"""
                mutation Example($v: String = "value") {
                    action: {{name}}(request: {code: $v}) { alias: key }
                }
                """);
            var log = new GraphQlLogData(document, document.Definitions.OfType<OperationDefinitionNode>().Single(), root);
            var payload = log.ProtectJson("""{"v":"value","action":{"alias":"result-key","code":"result-code"}}""");
            Assert.Equal(name == "createTenant", log.Query.Contains("value"));
            Assert.Equal(name == "createTenant", payload.Contains("value"));
            Assert.Equal(name == "createTenant", payload.Contains("result-code"));
            Assert.Equal(name != "generateCaptcha", payload.Contains("result-key"));
        }

        public AuditLogsTypeInterceptorTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task AuditFieldsImplicitlyShouldWork()
        {
            // Arrange
            
            var schema = ScopedService.GetService<ISchema>();
            schema.MutationType.Fields.TryGetField(nameof(AuditLogTestMutation.AuditLogTestMutationField).ToCamelCase(), out var field1).ShouldBeTrue();
            field1.Directives.Any(x => x.Type.RuntimeType == typeof(AuditDirectiveType)).ShouldBeTrue();
            schema.MutationType.Fields["deleteAuditInheritedDeleteEntity"].Directives
                .Count(x => x.Type.Name == AuditDirectiveType.DirectiveName).ShouldBe(1);
        }

        [Fact]
        public void EachBuiltInAuthenticationMutationIsAuditedOnce()
        {
            var fields = ScopedService.GetRequiredService<ISchema>().MutationType!.Fields;
            string[] expected = ["authenticate", "federateAuthenticate", "resolveLogin", "linkLogin",
                "registerAndLinkLogin", "register", "cancelAuthentication"];
            foreach (var name in expected)
                Assert.Single(fields[name].Directives, directive => directive.Type.Name == AuditDirectiveType.DirectiveName);
        }
    }
}
