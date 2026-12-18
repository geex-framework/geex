using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Extensions.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.ApprovalFlows;

public static class FlowSubmitGate
{
    public static async Task<bool> IsEnabled(IUnitOfWork uow, string moduleKey)
    {
        var config = await GetConfiguration(uow);
        return config is JsonObject modules
            && modules[moduleKey] is JsonObject module
            && module["useFlow"] is JsonValue value
            && value.TryGetValue<bool>(out var enabled)
            && enabled;
    }

    internal static async Task<JsonNode> GetConfiguration(IUnitOfWork uow)
    {
        var setting = await uow.ServiceProvider.GetRequiredService<ISettingService>()
            .GetSetting(ApprovalFlowSettings.FlowSubmitConfig);
        return setting?.Value ?? new JsonObject();
    }
}
