namespace Geex.Extensions.Mocking;

public sealed class MockingCapabilities
{
    public bool Enabled { get; init; }
    public bool WechatWeb { get; init; }
    public bool Payments { get; init; }
    public bool Sms { get; init; }
    public bool Management { get; init; }
}
