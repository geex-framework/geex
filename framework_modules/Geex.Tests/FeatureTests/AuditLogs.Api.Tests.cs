using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Path = System.IO.Path;
using Geex.Extensions.AuditLogs;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Gql.Types;
using HotChocolate;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public class AuditReadTestQuery : QueryExtension<AuditReadTestQuery>
{
    protected override void Configure(IObjectTypeDescriptor<AuditReadTestQuery> descriptor)
    {
        descriptor.Field(x => x.AuditRead(default!)).Audit();
        base.Configure(descriptor);
    }

    public string AuditRead(string marker) => marker;
}

public class AuditWriteTestMutation : MutationExtension<AuditWriteTestMutation>
{
    protected override void Configure(IObjectTypeDescriptor<AuditWriteTestMutation> descriptor)
    {
        descriptor.Field(x => x.AuditWriteSuccess(default!)).Audit();
        descriptor.Field(x => x.AuditWriteDisabled(default!)).Audit(false);
        descriptor.Field(x => x.AuditWriteFailure(default!)).Audit();
        descriptor.Field(x => x.AuditWriteReportedFailure(default!, default!)).Audit();
        base.Configure(descriptor);
    }

    public string? AuditWriteSuccess(string marker) => marker;
    public string? AuditWriteDisabled(string marker) => marker;
    public string? AuditWriteFailure(string marker) => throw new InvalidOperationException(marker);
    public string? AuditWriteReportedFailure(string marker, IResolverContext context)
    {
        context.ReportError(ErrorBuilder.New().SetMessage(marker).SetCode("AUDIT_TEST_REPORTED_ERROR").Build());
        return null;
    }
}

[Collection(nameof(TestsCollection))]
public class AuditLogsApiTests : TestsBase
{
    public AuditLogsApiTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task Request_trace_id_links_the_http_response_and_the_persisted_audit_fields()
    {
        var traceId = System.Diagnostics.ActivityTraceId.CreateRandom().ToString();
        var operation = "auditTrace" + Guid.NewGuid().ToString("N");
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("traceparent", $"00-{traceId}-0123456789abcdef-01");
        var request = new
        {
            query = $"mutation {operation} {{ succeeded: auditWriteSuccess(marker: \"ok\") failed: auditWriteReportedFailure(marker: \"bad\") }}",
        };
        using var response = await client.PostAsJsonAsync("/graphql", request);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("ok", body["data"]!["succeeded"]!.GetValue<string>());
        Assert.Equal("AUDIT_TEST_REPORTED_ERROR", body["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal(traceId, Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        Assert.Equal(traceId, body["extensions"]!["tracing"]!["traceId"]!.GetValue<string>());

        using var reader = SuperAdminClient;
        var query = """
            query ReadByTrace($traceId: String!) {
                auditLogs(filter: { traceId: { eq: $traceId } }) {
                    items { traceId operationName isSuccess }
                    totalCount
                }
            }
            """;
        var (result, _) = await reader.PostGqlRequest(query, new { traceId });
        Assert.Null(result["errors"]);
        var records = result["data"]!["auditLogs"]!["items"]!.AsArray();
        Assert.Equal(2, records.Count);
        Assert.All(records, row =>
        {
            Assert.Equal(traceId, row!["traceId"]!.GetValue<string>());
            Assert.Equal(operation, row["operationName"]!.GetValue<string>());
        });
        Assert.Equal([false, true], records.Select(row => row!["isSuccess"]!.GetValue<bool>()).Order().ToArray());
        await WriteEvidence(nameof(Request_trace_id_links_the_http_response_and_the_persisted_audit_fields),
            new { request, traceId, query }, result, ReadOperationLogs(operation));
    }

    [Fact]
    public async Task NoLog_skips_tracing_but_keeps_the_request_id_and_audit_record()
    {
        using var client = SuperAdminClient;
        var operation = "auditNoLog" + Guid.NewGuid().ToString("N");
        var request = new { query = $"query {operation} @noLog {{ auditRead(marker: \"quiet\") }}" };
        using var response = await client.PostAsJsonAsync("/graphql", request);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Null(body["errors"]);
        Assert.Null(body["extensions"]?["tracing"]);
        Assert.Equal("quiet", body["data"]!["auditRead"]!.GetValue<string>());
        var traceId = Assert.Single(response.Headers.GetValues("X-Trace-Id"));
        Assert.Matches("^[0-9a-f]{32}$", traceId);
        var logs = ReadOperationLogs(operation);
        Assert.Equal(traceId, Assert.Single(logs).TraceId);
        await WriteEvidence(nameof(NoLog_skips_tracing_but_keeps_the_request_id_and_audit_record), new { request, traceId }, body, logs);
    }

    [Fact]
    public async Task QueryAuditLogsShouldWork()
    {
        var logId = ObjectId.GenerateNewId().ToString();
        var operation = "auditQuery" + Guid.NewGuid().ToString("N");
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Attach(new AuditLog
            {
                Id = logId,
                OperationName = operation,
                OperationType = OperationType.Mutation,
                IsSuccess = true,
                OperatorId = GeexConstants.SuperAdminId,
            });
            await uow.SaveChanges();
        }

        var client = SuperAdminClient;
        var query = """
            query($id: String!) {
                auditLogs(filter: { id: { eq: $id } }, take: 10) {
                    items { id traceId operationName isSuccess }
                    totalCount
                }
            }
            """;
        var variables = new { id = logId };
        var (responseData, responseString) = await client.PostGqlRequest(query, variables);
        responseString.ShouldNotContain("errors");
        responseData["data"]["auditLogs"]["totalCount"].GetValue<int>().ShouldBe(1);
        responseData["data"]["auditLogs"]["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(logId);
        Assert.Null(responseData["data"]!["auditLogs"]!["items"]![0]!["traceId"]);
        await WriteEvidence(nameof(QueryAuditLogsShouldWork), new { query, variables }, responseData, ReadOperationLogs(operation));
    }

    [Fact]
    public async Task DeleteAuditLogsShouldWork()
    {
        string logId;
        var operation = "auditDelete" + Guid.NewGuid().ToString("N");
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var log = new AuditLog
            {
                OperationName = operation,
                OperationType = OperationType.Mutation,
                IsSuccess = true,
            };
            uow.Attach(log);
            await uow.SaveChanges();
            logId = log.Id;
        }

        var client = SuperAdminClient;
        var mutation = """
            mutation($ids: [String!]!) {
                deleteAuditLogs(ids: $ids)
            }
            """;
        var (rejected, _) = await client.PostGqlRequest(mutation,
            new { ids = new[] { logId, global::MongoDB.Bson.ObjectId.GenerateNewId().ToString() } }, ignoreError: true);
        rejected["errors"].ShouldNotBeNull();
        ReadOperationLogs(operation).Count().ShouldBe(1);
        var variables = new { ids = new[] { logId, logId } };
        var (responseData, responseString) = await client.PostGqlRequest(mutation, variables);
        responseString.ShouldNotContain("errors");
        responseData["data"]["deleteAuditLogs"].GetValue<long>().ShouldBe(1);
        var rows = ReadOperationLogs(operation);
        rows.ShouldBeEmpty();
        await WriteEvidence(nameof(DeleteAuditLogsShouldWork), new { query = mutation, variables }, responseData, rows);
    }

    [Fact]
    public async Task EnabledOperationIsPersistedBeforeResponseCompletes()
    {
        var operation = "auditSuccess" + Guid.NewGuid().ToString("N");
        var marker = "value-" + Guid.NewGuid().ToString("N");
        var query = $"mutation {operation}($marker: String!) {{ auditWriteSuccess(marker: $marker) }}";
        var variables = new { marker };
        var (response, body) = await SuperAdminClient.PostGqlRequest(query, variables);
        body.ShouldNotContain("errors");
        response["data"]["auditWriteSuccess"].GetValue<string>().ShouldBe(marker);

        var rows = ReadOperationLogs(operation);
        rows.Length.ShouldBe(1);
        rows[0].IsSuccess.ShouldBeTrue();
        rows[0].OperationType.ShouldBe(OperationType.Mutation);
        rows[0].Variables!["marker"]!.GetValue<string>().ShouldBe(marker);
        rows[0].Result!.GetValue<string>().ShouldBe(marker);
        await WriteEvidence(nameof(EnabledOperationIsPersistedBeforeResponseCompletes), new { query, variables }, response, rows);
    }

    [Fact]
    public async Task AuditedQueryPersistsWhileOperationTrackingIsDisabled()
    {
        var operation = "auditRead" + Guid.NewGuid().ToString("N");
        var marker = "read-" + Guid.NewGuid().ToString("N");
        var query = $"query {operation}($marker: String!) {{ unitOfWorkTracking queryProviderTracking auditRead(marker: $marker) }}";
        var variables = new { marker };
        var (response, body) = await SuperAdminClient.PostGqlRequest(query, variables);

        body.ShouldNotContain("errors");
        response["data"]["unitOfWorkTracking"].GetValue<bool>().ShouldBeFalse();
        response["data"]["queryProviderTracking"].GetValue<bool>().ShouldBeFalse();
        response["data"]["auditRead"].GetValue<string>().ShouldBe(marker);
        var rows = ReadOperationLogs(operation);
        rows.Length.ShouldBe(1);
        rows[0].IsSuccess.ShouldBeTrue();
        rows[0].OperationType.ShouldBe(OperationType.Query);
        rows[0].Variables!["marker"]!.GetValue<string>().ShouldBe(marker);
        rows[0].Result!.GetValue<string>().ShouldBe(marker);
        await WriteEvidence(nameof(AuditedQueryPersistsWhileOperationTrackingIsDisabled), new { query, variables }, response, rows);
    }

    [Fact]
    public async Task ExplicitlyDisabledOperationDoesNotCreateLog()
    {
        var operation = "auditDisabled" + Guid.NewGuid().ToString("N");
        var query = $"mutation {operation} {{ auditWriteDisabled(marker: \"disabled\") }}";
        var (response, body) = await SuperAdminClient.PostGqlRequest(query);
        body.ShouldNotContain("errors");
        var rows = ReadOperationLogs(operation);
        rows.ShouldBeEmpty();
        await WriteEvidence(nameof(ExplicitlyDisabledOperationDoesNotCreateLog), new { query }, response, rows);
    }

    [Fact]
    public async Task ExceptionIsPersistedAsFailedOperation()
    {
        var operation = "auditFailure" + Guid.NewGuid().ToString("N");
        var marker = "failure-" + Guid.NewGuid().ToString("N");
        var request = new
        {
            query = $"mutation {operation}($marker: String!) {{ auditWriteFailure(marker: $marker) }}",
            variables = new { marker },
        };
        using var response = await SuperAdminClient.PostAsJsonAsync("/graphql", request);
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var error = body["errors"]!.AsArray().Single()!;
        error["path"]![0]!.GetValue<string>().ShouldBe("auditWriteFailure");
        error["extensions"]!["message"]!.GetValue<string>().ShouldBe(marker);
        var rows = ReadOperationLogs(operation);
        rows.Length.ShouldBe(1);
        rows[0].IsSuccess.ShouldBeFalse();
        rows[0].Result!.ToJsonString().ShouldContain(marker);
        await WriteEvidence(nameof(ExceptionIsPersistedAsFailedOperation), request, body, rows, (int)response.StatusCode);
    }

    [Fact]
    public async Task ReportedErrorIsReturnedToClientAndStoredInFailureDetails()
    {
        var operation = "auditReported" + Guid.NewGuid().ToString("N");
        var marker = "reported-" + Guid.NewGuid().ToString("N");
        var query = $"mutation {operation}($marker: String!) {{ auditWriteReportedFailure(marker: $marker) }}";
        var variables = new { marker };
        var (response, body) = await SuperAdminClient.PostGqlRequest(query, variables);
        body.ShouldContain("AUDIT_TEST_REPORTED_ERROR");
        body.ShouldContain(marker);
        var rows = ReadOperationLogs(operation);
        rows.Length.ShouldBe(1);
        rows[0].IsSuccess.ShouldBeFalse();
        rows[0].Result!.ToJsonString().ShouldContain(marker);
        rows[0].Result!.ToJsonString().ShouldContain("AUDIT_TEST_REPORTED_ERROR");
        await WriteEvidence(nameof(ReportedErrorIsReturnedToClientAndStoredInFailureDetails), new { query, variables }, response, rows);
    }

    [Fact]
    public async Task ReportedErrorDoesNotContaminateAnotherFieldInSameOperation()
    {
        var operation = "auditMixed" + Guid.NewGuid().ToString("N");
        var marker = "mixed-" + Guid.NewGuid().ToString("N");
        var query = $"mutation {operation}($marker: String!) {{ failed: auditWriteReportedFailure(marker: $marker) succeeded: auditWriteSuccess(marker: $marker) }}";
        var variables = new { marker };
        var (response, body) = await SuperAdminClient.PostGqlRequest(query, variables);
        body.ShouldContain("AUDIT_TEST_REPORTED_ERROR");
        response["data"]["succeeded"].GetValue<string>().ShouldBe(marker);
        var rows = ReadOperationLogs(operation);
        rows.Length.ShouldBe(2);
        var success = rows.Single(x => x.IsSuccess);
        success.Result!.GetValue<string>().ShouldBe(marker);
        rows.Single(x => !x.IsSuccess).Result!.ToJsonString().ShouldContain("AUDIT_TEST_REPORTED_ERROR");
        await WriteEvidence(nameof(ReportedErrorDoesNotContaminateAnotherFieldInSameOperation), new { query, variables }, response, rows);
    }

    private static async Task WriteEvidence(string testCase, object request, JsonNode response, AuditLog[] logs, int? status = null)
    {
        var root = Environment.GetEnvironmentVariable("PP_BACKEND_EVIDENCE");
        if (string.IsNullOrWhiteSpace(root)) return;
        var directory = Path.Combine(root, "cases");
        Directory.CreateDirectory(directory);
        var observations = new[]
        {
            new
            {
                endpoint = "/graphql", request, status, response,
                logCount = logs.Length,
                logs = logs.Select(log => new
                {
                    log.Id, log.TraceId, log.OperationName, operationType = log.OperationType.ToString(), log.IsSuccess,
                    log.Variables, log.Result,
                }).ToArray(),
            },
        };
        await File.WriteAllTextAsync(Path.Combine(directory, $"audit-{testCase}.json"),
            JsonSerializer.Serialize(new { testCase, observations }));
    }

    private AuditLog[] ReadOperationLogs(string operation)
    {
        using var scope = ScopedService.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<AuditLog>()
            .Where(x => x.OperationName == operation).ToArray();
    }
}
