using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;


namespace Geex.Tests
{
    internal static class TestExtensions
    {
        public static async Task<string> ReadDefaultRoleRevision(this HttpClient client)
        {
            var (data, _) = await client.PostGqlRequest("query { defaultRoleRevision }");
            return data["data"]!["defaultRoleRevision"]!.GetValue<string>();
        }

        public static async Task<string> ReadUserGrantRevision(this HttpClient client, string userId)
        {
            var (data, _) = await client.PostGqlRequest(
                "query($userId: String!) { userPermissionDetails(userId: $userId) { permissionRevision } }", new { userId });
            return data["data"]!["userPermissionDetails"]!["permissionRevision"]!.GetValue<string>();
        }

        public static async Task<string> ReadRoleGrantRevision(this HttpClient client, string roleId)
        {
            var (data, _) = await client.PostGqlRequest(
                "query($roleId: String!) { rolePermissionPreview(roleId: $roleId, allowedPermissions: []) { permissionRevision } }", new { roleId });
            return data["data"]!["rolePermissionPreview"]!["permissionRevision"]!.GetValue<string>();
        }

        public static async Task<string> ReadIdentityRevision(this HttpClient client, string collection, string id)
        {
            if (collection is not ("users" or "roles" or "orgs"))
                throw new ArgumentOutOfRangeException(nameof(collection));
            var (data, _) = await client.PostGqlRequest(
                "query($id: String!) { " + collection + "(filter: { id: { eq: $id } }) { items { id revision } } }", new { id });
            var item = Assert.Single(data["data"]![collection]!["items"]!.AsArray())!;
            Assert.Equal(id, (string?)item["id"]);
            return item["revision"]!.GetValue<string>();
        }

        public static async Task WriteBusinessEvidence(string testCase, object observation)
        {
            var root = Environment.GetEnvironmentVariable("PP_BACKEND_EVIDENCE");
            if (string.IsNullOrWhiteSpace(root)) return;
            var directory = Path.Combine(root, "cases");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, $"{testCase}-{Guid.NewGuid():N}.json"),
                JsonSerializer.Serialize(new { testCase, observations = new[] { observation } }));
        }

        /// <summary>
        /// 解析GraphQL响应并返回dynamic对象，方便访问结果
        /// </summary>
        public static async Task<(JsonNode, string)> ParseGraphQLResponse(this HttpResponseMessage response, bool ignoreError = false)
        {
            var responseString = await response.Content.ReadAsStringAsync();
            JsonNode? result = JsonNode.Parse(responseString);
            if (!ignoreError)
            {
                try
                {
                    response.EnsureSuccessStatusCode();
                }
                catch (Exception e)
                {
                    var errorNode = result["errors"];
                    if (errorNode != default)
                    {
                        throw new Exception(errorNode.ToJsonString(), e);
                    }
                    throw;
                }
            }
            return (result, responseString);
        }

        public static async Task<(JsonNode responseData, string responseString)> PostGqlRequest<T>(
            this HttpClient client,
            string endpoint,
            string query,
            T variables = default,
            bool ignoreError = false
            )
        {
            var request = new
            {
                query = query,
                variables = variables
            };

            using var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(endpoint, content);
            await CaptureGraphQlAttribute.Record(client, query, variables, response);
            return await response.ParseGraphQLResponse(ignoreError);
        }

        public static async Task<(JsonNode responseData, string responseString)> PostGqlRequest<T>(
            this HttpClient client,
            string query,
            T variables = default,
            bool ignoreError = false)
        {
            return await client.PostGqlRequest<T>("/graphql", query, variables, ignoreError);
        }

        public static async Task<(JsonNode responseData, string responseString)> PostGqlRequest(
            this HttpClient client,
            string endpoint,
            string query,
            bool ignoreError = false)
        {
            return await client.PostGqlRequest(endpoint, query, default(object), ignoreError);
        }

        public static async Task<(JsonNode responseData, string responseString)> PostGqlRequest(
            this HttpClient client,
            string query,
            bool ignoreError = false)
        {
            return await client.PostGqlRequest("/graphql", query, default(object), ignoreError);
        }
    }
}
