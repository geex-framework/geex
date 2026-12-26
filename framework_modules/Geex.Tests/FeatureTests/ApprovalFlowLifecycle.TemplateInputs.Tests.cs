using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Text")]
    [InlineData("Select")]
    [InlineData("MultiSelect")]
    public async Task TemplateCollectionsUseTheSameRulesForCreationAndReplacement(string? type)
    {
        using var client = SuperAdminClient;
        var templates = ScopedService.GetRequiredService<IUnitOfWork>().DbContext.Collection<ApprovalFlowTemplate>();
        var name = ObjectId.GenerateNewId().ToString();
        const string create = """
            mutation($request: CreateApprovalFlowTemplateRequest!) { createApprovalFlowTemplate(request: $request) { id } }
            """;
        const string edit = """
            mutation($request: EditApprovalFlowTemplateRequest!) { editApprovalFlowTemplate(request: $request) { id } }
            """;
        var invalid = type is "Select" or "MultiSelect";
        var fields = type == null ? null : new[] { new { key = "reason", name = "Reason", type, options = (string[]?)null } };
        var nodes = new[] { new { id = "review", name = "Review", auditRole = "Manager", carbonCopyUserIds = (string[]?)null, formFields = fields } };
        var request = new { name, description = "Initial", tags = (string[]?)null, formFields = fields, approvalFlowNodeTemplates = nodes };
        var result = await Execute(client, create, new { request });
        CheckResponse(result);
        var inserted = await templates.Find(x => x.Name == name).SingleOrDefaultAsync();
        if (invalid) Assert.Null(inserted);
        else CheckCollections(inserted!);

        var original = await Execute(client, create, new
        {
            request = new
            {
                name = name + "-original", description = "Original", tags = new[] { "Important" },
                approvalFlowNodeTemplates = new[] { new { id = "review", name = "Review", auditRole = "Manager" } }
            }
        });
        Assert.Null(original["errors"]);
        var id = (string)original["data"]!["createApprovalFlowTemplate"]!["id"]!;
        var before = await templates.Find(x => x.Id == id).SingleAsync();
        var change = new
        {
            id, revision = before.Revision, name = name + "-changed", description = "Updated",
            tags = (string[]?)null, formFields = fields, approvalFlowNodeTemplates = nodes
        };
        CheckResponse(await Execute(client, edit, new { request = change }));
        var after = await templates.Find(x => x.Id == id).SingleAsync();
        if (invalid)
        {
            Assert.Equal(before.Revision, after.Revision);
            Assert.Equal(before.Name, after.Name);
            Assert.Equal(before.Tags, after.Tags);
        }
        else
        {
            Assert.NotEqual(before.Revision, after.Revision);
            Assert.Equal(change.name, after.Name);
            CheckCollections(after);
            var stale = await Execute(client, edit, new { request = change }, System.Net.HttpStatusCode.Conflict);
            Assert.Equal("Conflict", (string?)stale["errors"]![0]!["extensions"]!["code"]);
            Assert.Equal(after.Revision, (await templates.Find(x => x.Id == id).SingleAsync()).Revision);
        }

        void CheckResponse(JsonNode response)
        {
            if (!invalid)
            {
                Assert.Null(response["errors"]);
                return;
            }
            Assert.NotNull(response["errors"]);
            var error = Assert.Single(response["errors"]!.AsArray())!;
            Assert.Equal("VALIDATION_ERROR", (string?)error["extensions"]?["code"]);
            Assert.Contains("Reason", (string)error["message"]!);
        }

        void CheckCollections(ApprovalFlowTemplate saved)
        {
            Assert.Empty(saved.Tags);
            var node = Assert.Single(saved.Nodes);
            Assert.Empty(node.CarbonCopyUserIds);
            if (type == null)
            {
                Assert.Empty(saved.FormFields);
                Assert.Empty(node.FormFields);
                return;
            }
            Assert.Empty(Assert.Single(saved.FormFields).Options);
            Assert.Empty(Assert.Single(node.FormFields).Options);
        }
    }
}
