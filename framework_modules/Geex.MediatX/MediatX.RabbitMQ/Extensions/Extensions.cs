using System;
using System.Security.Cryptography;
using System.Text;

using MediatX.RabbitMQ;
using Geex.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RabbitMQ.Client;

namespace MediatX
{
    /// <summary>
    /// Provides extension methods for various classes.
    /// </summary>
    public static class Extensions
    {
        internal static IConnection CreateConnection(this MessageDispatcherOptions options) =>
            new ConnectionFactory
            {
                HostName = options.HostName,
                UserName = options.Username,
                Password = options.Password,
                VirtualHost = options.VirtualHost,
                Port = options.Port,
                DispatchConsumersAsync = true
            }.CreateConnection();

        /// <summary>
        /// Add the MediatX RabbitMQ message dispatcher to the service collection, allowing it to be resolved and used.
        /// </summary>
        /// <param name="services">The service collection to add the message dispatcher to.</param>
        /// <param name="config">The configuration settings for the message dispatcher.</param>
        /// <returns>The updated service collection.</returns>
        public static IServiceCollection AddMediatXRabbitMQ(this IServiceCollection services, Action<MessageDispatcherOptions> config)
        {
            // Resolve each subscription without constructing the other queues' dependencies.
            // Leave shared instances and custom factories with their original registrations.
            for (var i = services.Count - 1; i >= 0; i--)
            {
                var registration = services[i];
                if (registration.IsKeyedService || registration.Lifetime == ServiceLifetime.Singleton ||
                    registration.ImplementationType is not { } handler || handler.ContainsGenericParameters ||
                    !typeof(IDistributedEventHandler).IsAssignableFrom(handler) || !registration.ServiceType.IsConstructedGenericType)
                    continue;

                var contract = registration.ServiceType.GetGenericTypeDefinition();
                if (contract == typeof(IEventHandler<>) || contract == typeof(MediatR.INotificationHandler<>))
                    services.TryAdd(ServiceDescriptor.Describe(handler, handler, registration.Lifetime));
            }

            services.Configure<MessageDispatcherOptions>(config);
            services.AddSingleton<IExternalMessageDispatcher, MessageDispatcher>();
            services.AddHostedService<RequestsManager>();
            return services;
        }

        /// <summary>
        /// Computes the hash value of a string using the specified HashAlgorithm.
        /// </summary>
        /// <param name="input">The input string to be hashed.</param>
        /// <param name="hashAlgorithm">The HashAlgorithm to be used for computing the hash value.</param>
        /// <returns>
        /// The hexadecimal representation of the computed hash value.
        /// </returns>
        public static string GetHash(this string input, HashAlgorithm hashAlgorithm)
        {
            byte[] data = hashAlgorithm.ComputeHash(Encoding.UTF8.GetBytes(input));
            var sBuilder = new StringBuilder();

            for (int i = 0; i < data.Length; i++)
            {
                sBuilder.Append(data[i].ToString("x2"));
            }

            return sBuilder.ToString();
        }

        /// <summary>
        /// Computes the hash value for the specified byte array using the specified hashing algorithm.
        /// </summary>
        /// <param name="input">The input byte array to compute the hash for.</param>
        /// <param name="hashAlgorithm">The hashing algorithm to use.</param>
        /// <returns>
        /// A string representation of the computed hash value.
        /// </returns>
        public static string GetHash(this byte[] input, HashAlgorithm hashAlgorithm)
        {
            byte[] data = hashAlgorithm.ComputeHash(input);
            var sBuilder = new StringBuilder();
            for (int i = 0; i < data.Length; i++)
            {
                sBuilder.Append(data[i].ToString("x2"));
            }

            return sBuilder.ToString();
        }
    }
}
