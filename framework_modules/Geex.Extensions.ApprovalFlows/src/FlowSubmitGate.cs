using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Extensions.Settings;
using Geex.Extensions.Settings.Core;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.ApprovalFlows;

public static class FlowSubmitGate
{
    public static async Task<bool> IsEnabled(IUnitOfWork uow, string moduleKey)
    {
        var config = await GetConfiguration(uow);
        return config is JsonObject modules
            && modules[moduleKey] is JsonObject module
            && ApprovalFlowSettings.TryReadUseFlow(module, out var enabled)
            && enabled;
    }

    internal static async Task<JsonNode> GetConfiguration(IUnitOfWork uow)
    {
        // 流程配置租户隔离(2026-12-31): 有租户上下文时只读租户作用域, 不再回落全局——空租户即未配置;
        // SaveFlowConfig 保存端本就按租户作用域写入, 存量全局配置由数据回填复制为 default 租户的租户级配置
        var tenantCode = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
        if (!string.IsNullOrEmpty(tenantCode))
        {
            var tenantSetting = uow.DbContext.Query<Setting>().SingleOrDefault(x =>
                x.Name == ApprovalFlowSettings.FlowSubmitConfig
                && x.Scope == SettingScopeEnumeration.Tenant && x.ScopedKey == tenantCode);
            return tenantSetting?.Value ?? new JsonObject();
        }
        var setting = await uow.ServiceProvider.GetRequiredService<ISettingService>()
            .GetSetting(ApprovalFlowSettings.FlowSubmitConfig);
        return setting?.Value ?? new JsonObject();
    }

    // pims 旧入口：与 V11 internal 默认接口方法同程序集，可直接调用，状态校验由 ChangeStatus/ValidateTransition 完成。
    public static async Task DefaultSubmit<TInterface, TEntity>(IUnitOfWork uow, string[] ids, string? remark)
        where TInterface : IApproveEntity, IEntityBase where TEntity : TInterface
    {
        var entities = uow.Query<TEntity>().Where(x => ids.Contains(x.Id)).ToList();
        if (!entities.Any())
            throw new BusinessException(GeexExceptionType.NotFound);

        foreach (var entity in entities)
        {
            if (entity is { DbContext: null })
                uow.Attach(entity);
            await entity.Submit<TInterface>(remark);
        }
    }
}
