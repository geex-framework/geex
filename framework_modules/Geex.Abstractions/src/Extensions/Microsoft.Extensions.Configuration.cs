using Geex;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.Configuration
{
    public static class Extensions
    {
        public static string GetAppHostAddress(this IConfiguration configuration)
        {
            return configuration.GetValue<string>("App:HostAddress");
        }

        public static TModuleOption GetModuleOptions<TModuleOption>(this IConfiguration configuration)
            where TModuleOption : GeexModuleOptions, new()
        {
            var options = new TModuleOption();
            var section = configuration.GetSection(options.BindSection);
            section.Bind(options);
            options.ConfigurationSection = section;
            return options;
        }
    }
}
