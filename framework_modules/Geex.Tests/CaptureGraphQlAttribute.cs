using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Language;
using Xunit.Sdk;

[assembly: Geex.Tests.CaptureGraphQl]

namespace Geex.Tests;

internal sealed class CaptureGraphQlAttribute : BeforeAfterTestAttribute
{
    private static readonly AsyncLocal<Attempt?> Current = new();

    public override void Before(MethodInfo methodUnderTest)
    {
        var root = Environment.GetEnvironmentVariable("PP_BACKEND_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(root))
            Current.Value = new Attempt(Path.Combine(root, "graphql"), methodUnderTest);
    }

    public override void After(MethodInfo methodUnderTest) => Current.Value = null;

    internal static void Identify(HttpClient client, string userId) => Current.Value?.Identify(client, userId);

    internal static async Task Record<T>(HttpClient client, string query, T variables, HttpResponseMessage response)
    {
        if (Current.Value is not { } attempt) return;
        var body = await response.Content.ReadAsStringAsync();
        var (request, result) = Protect(query, variables, body);
        attempt.Write(client, response, request, result);
    }

    internal static (JsonNode? Request, JsonNode? Response) Protect<T>(string query, T variables, string body)
    {
        try
        {
            var document = Utf8GraphQLParser.Parse(query);
            var operation = document.Definitions.OfType<OperationDefinitionNode>().Single();
            var log = new GraphQlLogData(document, operation);
            var request = JsonSerializer.Serialize(new { query = log.Query, variables });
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
        private readonly Dictionary<HttpClient, string> _users = new();
        private readonly Lock _lock = new();
        private int _sequence;

        public void Identify(HttpClient client, string userId)
        {
            lock (_lock) _users[client] = userId;
        }

        public void Write(HttpClient client, HttpResponseMessage response, JsonNode? request, JsonNode? result)
        {
            lock (_lock)
            {
                var role = client.DefaultRequestHeaders.Authorization?.Scheme switch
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
                    at = DateTimeOffset.UtcNow,
                    role,
                    userId = _users.GetValueOrDefault(client),
                    endpoint = response.RequestMessage?.RequestUri?.AbsolutePath,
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
