using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Authorization.Core.Casbin;

/// <summary>Notifications expire remote snapshots early. Every access decision still checks committed data.</summary>
internal sealed class PolicyInvalidation(CasbinPolicyCache cache, IRedisConnectionPoolManager pool,
    GeexCoreModuleOptions options, IHostEnvironment environment, ILogger<PolicyInvalidation> logger) : IHostedService
{
    private readonly RedisChannel _channel = RedisChannel.Literal(
        GeexSubscriptionTopics.Prefix(options, environment.EnvironmentName) + "authorization:invalidate");
    private readonly string _instance = Guid.NewGuid().ToString("N");
    private ChannelMessageQueue? _subscription;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _subscription = await pool.GetConnection().GetSubscriber().SubscribeAsync(_channel);
            _subscription.OnMessage(message =>
            {
                if (message.Message != _instance) cache.Invalidate();
            });
        }
        catch (Exception error) when (error is RedisException or TimeoutException)
        {
            logger.LogWarning(error, "Policy notifications unavailable. Committed policy checks remain active.");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_subscription != null) await _subscription.UnsubscribeAsync();
    }

    internal Task PublishAsync() => pool.GetConnection().GetSubscriber().PublishAsync(_channel, _instance);
}
