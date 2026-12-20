using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Tests.UnitTests;

public sealed class ApprovalFlowSettingsTests
{
    [Fact]
    public async Task Normalization_preserves_internal_spaces_and_leaves_the_input_unchanged()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var input = new JsonArray("\tProject A ", "project A", " 采购\u3000");
        var result = await ApprovalFlowSettings.Tags.ValidateAndNormalizeAsync(input, services);
        Assert.True(JsonNode.DeepEquals(new JsonArray("Project A", "project A", "采购"), result));
        Assert.True(JsonNode.DeepEquals(new JsonArray("\tProject A ", "project A", " 采购\u3000"), input));
    }

    [Theory]
    [InlineData("""{"a":{"useFlow":true},"b":{"useFlow":null}}""")]
    [InlineData("""{"a":{"useFlow":true},"b":{"useFlow":false,"defaultTag":[]}}""")]
    public async Task An_invalid_later_module_rejects_the_whole_configuration(string json)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var input = JsonNode.Parse(json);
        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            ApprovalFlowSettings.FlowSubmitConfig.ValidateAndNormalizeAsync(input, services));
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), input));
    }
}
