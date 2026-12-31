using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Language;
using Xunit.Sdk;

[assembly: Geex.Tests.CaptureGraphQl]

namespace Geex.Tests;

internal sealed class CaptureGraphQlAttribute : BeforeAfterTestAttribute
{
    private const string Endpoint = "/graphql";
    private static readonly AsyncLocal<Attempt?> Current = new();

    public override void Before(MethodInfo methodUnderTest)
    {
        var root = Environment.GetEnvironmentVariable("PP_BACKEND_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(root))
            Current.Value = new Attempt(Path.Combine(root, "graphql"), methodUnderTest);
    }

    public override void After(MethodInfo methodUnderTest) => Current.Value = null;

    internal static bool Enabled => Current.Value is not null;

    internal sealed class Handler(string? userId, HotChocolate.ISchema schema) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Current.Value is not { } attempt || request.Method != HttpMethod.Post ||
                request.RequestUri?.AbsolutePath != Endpoint)
                return await base.SendAsync(request, cancellationToken);

            var startedAt = DateTimeOffset.UtcNow;
            var scheme = request.Headers.Authorization?.Scheme;
            var operations = await ReadOperations(request.Content, cancellationToken);
            var response = await base.SendAsync(request, cancellationToken);
            try
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                var (input, result) = Protect(operations, body, schema);
                attempt.Write(startedAt, scheme, userId, input, response, result);
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }

    internal static async Task<string> ReadOperations(HttpContent? content, CancellationToken cancellationToken)
    {
        if (content is MultipartFormDataContent form)
            content = form.OfType<StringContent>().FirstOrDefault(part =>
                part.Headers.ContentDisposition?.Name?.Trim('"') == "operations");
        else if (content?.Headers.ContentType?.MediaType != "application/json")
            return "";
        return content is null ? "" : await content.ReadAsStringAsync(cancellationToken);
    }

    internal static (JsonNode? Request, JsonNode? Response) Protect(string operations, string body, HotChocolate.ISchema? schema = null)
    {
        try
        {
            var input = JsonNode.Parse(operations)?.AsObject() ?? throw new JsonException();
            var query = input["query"]?.GetValue<string>() ?? throw new JsonException();
            var operationName = input["operationName"]?.GetValue<string>();
            var document = Utf8GraphQLParser.Parse(query);
            var operation = document.Definitions.OfType<OperationDefinitionNode>()
                .Single(op => operationName is null || op.Name?.Value == operationName);
            var root = operation.Operation switch
            {
                OperationType.Mutation => schema?.MutationType,
                OperationType.Subscription => schema?.SubscriptionType,
                _ => schema?.QueryType
            };
            var log = new GraphQlLogData(document, operation, root);
            // The selected operation cannot identify sensitive variables belonging to other operations.
            var variables = input["variables"]?.AsObject()
                .Where(p => operation.VariableDefinitions.Any(d => d.Variable.Name.Value == p.Key)).ToDictionary();
            var request = JsonSerializer.Serialize(new { query = log.Query, operationName, variables });
            return (JsonNode.Parse(log.ProtectJson(request)), JsonNode.Parse(log.ProtectJson(body)));
        }
        catch (Exception e) when (e is SyntaxException or InvalidOperationException or ArgumentException or JsonException)
        {
            // An invalid or ambiguous document cannot identify sensitive variables and response aliases.
            return (JsonValue.Create(LogRedaction.Mask), JsonValue.Create(LogRedaction.Mask));
        }
    }

    private sealed class Attempt(string directory, MethodInfo method)
    {
        private readonly string _file = Path.Combine(directory, $"{Guid.NewGuid():N}.jsonl");
        private readonly Lock _lock = new();
        private int _sequence;

        public void Write(DateTimeOffset startedAt, string? scheme, string? userId, JsonNode? request,
            HttpResponseMessage response, JsonNode? result)
        {
            lock (_lock)
            {
                var role = scheme switch
                {
                    null => "anonymous",
                    "SuperAdmin" => "super-admin",
                    "Local" => "local-user",
                    _ => "other"
                };
                var record = new
                {
                    test = $"{method.DeclaringType?.FullName}.{method.Name}",
                    step = ++_sequence,
                    startedAt,
                    at = DateTimeOffset.UtcNow,
                    role,
                    userId = scheme == "Local" ? userId : null,
                    endpoint = Endpoint,
                    request,
                    statusCode = (int)response.StatusCode,
                    response = result
                };
                Directory.CreateDirectory(directory);
                File.AppendAllText(_file, JsonSerializer.Serialize(record) + Environment.NewLine);
            }
        }
    }
}
