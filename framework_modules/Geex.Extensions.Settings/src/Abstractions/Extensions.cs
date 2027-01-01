using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Settings
{
    public static class Extensions
    {
        /// <summary>pims 旧契约：设置缓存键（含作用域与名称）。</summary>
        public static string GetRedisKey(this ISetting setting)
        {
            return $"Setting:{setting.Scope}{(setting.ScopedKey == default ? "" : $":{setting.ScopedKey}")}:{setting.Name}";
        }

        public static ISettingService? GetSettingService(this IUnitOfWork uow)
        {
            return uow.ServiceProvider.GetService<ISettingService>();
        }
    }
}
