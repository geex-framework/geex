namespace Geex;

public static class GeexSubscriptionTopics
{
    public static string Prefix(GeexCoreModuleOptions options, string environment) =>
        options.RedisKeyPrefix(environment) + "subscriptions:";
}
