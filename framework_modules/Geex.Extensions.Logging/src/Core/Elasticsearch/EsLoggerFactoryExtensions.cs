using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Configuration;

namespace Geex.Extensions.Logging.Elasticsearch
{
    public static class EsLoggerFactoryExtensions
    {
        /// <summary>
        /// Adds the Elasticsearch log provider.
        /// </summary>
        /// <param name="builder">The <see cref="ILoggingBuilder"/> to use.</param>
        public static ILoggingBuilder AddElasticsearch(this ILoggingBuilder builder)
        {
            builder.AddConfiguration();

            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, EsLoggerProvider>());
            LoggerProviderOptions.RegisterProviderOptions<EsLoggerOptions, EsLoggerProvider>(builder.Services);
            return builder;
        }


        /// <summary>
        /// Adds the Elasticsearch log provider with custom options.
        /// </summary>
        /// <param name="builder">The <see cref="ILoggingBuilder"/> to use.</param>
        /// <param name="configure"></param>
        public static ILoggingBuilder AddElasticsearch(this ILoggingBuilder builder, Action<EsLoggerOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            builder.AddElasticsearch();
            builder.Services.Configure(configure);
            return builder;
        }
    }
}
