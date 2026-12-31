using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Geex.Validation;
using Geex.Tests.SchemaTests.TestEntities;
using Geex.Gql.Types;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests
{
    /// <summary>
    /// 测试类: 用于测试Validation功能的API测试
    /// 包括基于Attribute和动态Configure的两种验证方式
    /// </summary>
    [Collection(nameof(TestsCollection))]
    public class ValidationApiTests : TestsBase
    {
        public ValidationApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Theory]
        [InlineData("score", "{score: 26}")]
        [InlineData("amount", "{amount: 83.01}")]
        [InlineData("labels", "{labels: []}")]
        [InlineData("labels", "{labels: [\"one\"]}")]
        [InlineData("password", "{password: \"short\"}")]
        public async Task AttributeRulesWorkWithoutFluentRegistration(string field, string input)
        {
            using var client = SuperAdminClient;
            var (response, _) = await client.PostGqlRequest(
                $"mutation {{ validateNestedInput(input: {input}) }}", ignoreError: true);

            Assert.True(response["errors"] != null, response.ToJsonString());
            var error = Assert.Single(response["errors"]!.AsArray())!;
            Assert.Equal(ValidateRule.ValidationErrorCode, (string?)error["extensions"]!["code"]);
            Assert.Equal($"argument 'input'.{field}", (string?)error["extensions"]!["fieldPath"]);
            Assert.Null(response["data"]?["validateNestedInput"]);
        }

        [Theory]
        [InlineData("score")]
        [InlineData("amount")]
        public async Task ExplicitNullRangeReturnsFieldError(string field)
        {
            using var client = SuperAdminClient;
            using var response = await client.PostAsJsonAsync("/graphql", new
            {
                query = "mutation($input: ValidateParentInput!) { validateNestedInput(input: $input) }",
                variables = new { input = new JsonObject { [field] = null } }
            });
            var body = await response.Content.ReadFromJsonAsync<JsonObject>();
            var error = Assert.Single(body!["errors"]!.AsArray())!;
            Assert.Equal(ValidateRule.ValidationErrorCode, (string?)error["extensions"]!["code"]);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal($"argument 'input'.{field}", (string?)error["extensions"]!["fieldPath"]);
            if (field == "score")
                Assert.StartsWith("Score must be between 27 and 83", (string?)error["message"]);
            Assert.Null(body["data"]?["validateNestedInput"]);
        }

        [Fact]
        public async Task OmittedOptionalRangeSkipsValidation()
        {
            var (result, _) = await SuperAdminClient.PostGqlRequest(
                "mutation { validateNestedInput(input: {}) }");
            Assert.Null(result["errors"]);
            Assert.True((bool)result["data"]!["validateNestedInput"]!);
        }

        [Fact]
        public async Task AttributeRulesAcceptBoundariesAndOmittedFields()
        {
            using var client = SuperAdminClient;
            var (response, _) = await client.PostGqlRequest("""
                mutation($input: ValidateParentInput!) { validateNestedInput(input: $input) }
                """, new { input = new { score = 27, amount = 83m, labels = new[] { "one", "two" } } });

            Assert.Null(response["errors"]);
            Assert.True((bool)response["data"]!["validateNestedInput"]!);
        }

        [Theory]
        [InlineData(false, "argument 'input'.contact.email")]
        [InlineData(true, "argument 'input'.members[1].email")]
        public async Task ValidatesNestedFieldsWhenParentHasNoDirectives(bool list, string expectedPath)
        {
            var valid = new { email = "test@example.com", password = "example", phone = "13800138000", age = 30 };
            var invalid = valid with { email = "invalid" };
            object input = list ? new { members = new[] { valid, invalid } } : new { contact = invalid };
            var (response, _) = await SuperAdminClient.PostGqlRequest("""
                mutation($input: ValidateParentInput!) {
                    validateNestedInput(input: $input)
                }
                """, new { input }, true);

            response["errors"].ShouldNotBeNull();
            var error = response["errors"][0]["extensions"];
            ((string)error["code"]).ShouldBe(ValidateRule.ValidationErrorCode);
            ((string)error["fieldPath"]).ShouldBe(expectedPath);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{ contact: null }")]
        [InlineData("{ members: [] }")]
        [InlineData("{ labels: null }")]
        public async Task AcceptsAbsentNullableChildren(string input)
        {
            var (response, _) = await SuperAdminClient.PostGqlRequest(
                $"mutation {{ validateNestedInput(input: {input}) }}", new { }, true);
            ((bool)response["data"]["validateNestedInput"]).ShouldBeTrue();
        }

        [Fact]
        public async Task QueryWithAttributeBasedValidation_ShouldWork()
        {
            // Arrange - 使用有效的参数
            var client = this.SuperAdminClient;
            var query = """
                query($email: String!, $name: String!) {
                    validateTestQueryField(email: $email, name: $name) {
                        id
                        validatedField
                        emailField
                        ageField
                        __typename
                    }
                }
                """;

            var validEmail = "test@example.com";
            var validName = "TestUser";

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { email = validEmail, name = validName }, true);

            // Assert
            responseData["data"].ShouldNotBeNull();
        }

        [Fact]
        public async Task QueryWithAttributeBasedValidation_InvalidEmail_ShouldFail()
        {
            // Arrange - 使用无效的邮箱
            var client = this.SuperAdminClient;
            var query = """
                query($email: String!, $name: String!) {
                    validateTestQueryField(email: $email, name: $name) {
                        id
                        validatedField
                        emailField
                        ageField
                        __typename
                    }
                }
                """;

            var invalidEmail = "invalid-email";
            var validName = "TestUser";

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { email = invalidEmail, name = validName }, true);

            // Assert - 应该出现验证错误
            responseData["errors"].ShouldNotBeNull();
            var error = responseData["errors"][0];
            ((string)error["extensions"]["code"]).ShouldBe(ValidateRule.ValidationErrorCode);
            ((string)error["message"]).ShouldContain("Invalid email format");
        }

        [Fact]
        public async Task QueryWithAttributeBasedValidation_ShortName_ShouldFail()
        {
            // Arrange - 使用太短的姓名
            var client = this.SuperAdminClient;
            var query = """
                query($email: String!, $name: String!) {
                    validateTestQueryField(email: $email, name: $name) {
                        id
                        validatedField
                        emailField
                        ageField
                        __typename
                    }
                }
                """;

            var validEmail = "test@example.com";
            var shortName = "Ab"; // 长度小于3

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { email = validEmail, name = shortName }, true);

            // Assert - 应该出现验证错误
            responseData["errors"].ShouldNotBeNull();
            var error = responseData["errors"][0];
            ((string)error["extensions"]["code"]).ShouldBe(ValidateRule.ValidationErrorCode);
            ((string)error["message"]).ShouldContain("Name must be at least 3 characters");
        }

        [Fact]
        public async Task MutationWithAttributeBasedValidation_ShouldWork()
        {
            // Arrange - 使用有效的参数
            var client = this.SuperAdminClient;
            var query = """
                mutation($name: String!, $count: Int!) {
                    validateTestMutationField(name: $name, count: $count)
                }
                """;

            var validName = "TestUser";
            var validCount = 50;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { name = validName, count = validCount }, true);

            // Assert
            responseData["data"].ShouldNotBeNull();
        }

        [Fact]
        public async Task MutationWithAttributeBasedValidation_InvalidCount_ShouldFail()
        {
            // Arrange - 使用超出范围的计数
            var client = this.SuperAdminClient;
            var query = """
                mutation($name: String!, $count: Int!) {
                    validateTestMutationField(name: $name, count: $count)
                }
                """;

            var validName = "TestUser";
            var invalidCount = 150; // 超出范围(1-100)

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { name = validName, count = invalidCount }, true);

            // Assert - 应该出现验证错误
            responseData["errors"].ShouldNotBeNull();
            var error = responseData["errors"][0];
            ((string)error["extensions"]["code"]).ShouldBe(ValidateRule.ValidationErrorCode);
            ((string)error["message"]).ShouldContain("Count must be between 1 and 100");
        }

        [Fact]
        public async Task ValidationRulesFromSchema_ShouldBeCorrectlyConfigured()
        {
            // Arrange & Act - 通过服务验证Schema配置
            using var scope = ScopedService.CreateScope();
            var schema = scope.ServiceProvider.GetService<HotChocolate.ISchema>();

            // Assert - 验证Schema中包含验证指令
            schema.ShouldNotBeNull();

            var queryType = schema.GetType<ObjectType>("Query");
            queryType.ShouldNotBeNull();

            var validateTestField = queryType.Fields.FirstOrDefault(f => f.Name == "validateTestQueryField");
            validateTestField.ShouldNotBeNull();

            // 验证参数上是否有验证指令
            var emailArg = validateTestField.Arguments.FirstOrDefault(a => a.Name == "email");
            emailArg.ShouldNotBeNull();
            var hasValidationDirective = emailArg.Directives.Any(d => d.Type.Name == ValidateDirective.DirectiveName);
            hasValidationDirective.ShouldBeTrue("Email argument should have validation directive");
        }
    }
}
