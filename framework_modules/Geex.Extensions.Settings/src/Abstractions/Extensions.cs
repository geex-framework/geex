using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Settings
{
    public static class Extensions
    {
        public static ISettingService? GetSettingService(this IUnitOfWork uow)
        {
            return uow.ServiceProvider.GetService<ISettingService>();
        }
    }
}
