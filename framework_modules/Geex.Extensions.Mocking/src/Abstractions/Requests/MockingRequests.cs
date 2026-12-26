using System.Text.Json.Nodes;
using MediatX;

namespace Geex.Extensions.Mocking.Requests;

public sealed record CreateMockRuleRequest
{
    public string Name { get; set; } = string.Empty;
    public MockTargetEnum Target { get; set; } = MockTargetEnum.WechatApiClient;
    public string Operation { get; set; } = string.Empty;
    public MockOutcomeEnum Outcome { get; set; } = MockOutcomeEnum.Return;
    public JsonNode? Match { get; set; }
    public JsonNode? Response { get; set; }
    public int Priority { get; set; }
    public int DelayMilliseconds { get; set; }
    public bool Enabled { get; set; } = true;
}
public sealed record EditMockRuleRequest
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public MockTargetEnum Target { get; set; } = MockTargetEnum.WechatApiClient;
    public string Operation { get; set; } = string.Empty;
    public MockOutcomeEnum Outcome { get; set; } = MockOutcomeEnum.Return;
    public JsonNode? Match { get; set; }
    public JsonNode? Response { get; set; }
    public int Priority { get; set; }
    public int DelayMilliseconds { get; set; }
    public bool Enabled { get; set; } = true;
}
public sealed record DeleteMockRuleRequest
{
    public string Id { get; set; } = string.Empty;
}
public sealed record SetMockRuleEnabledRequest
{
    public string Id { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

public sealed record CreateMockWechatProfileRequest
{
    public string OpenId { get; set; } = string.Empty;
    public string Nickname { get; set; } = string.Empty;
    public string? UnionId { get; set; }
    public string? Avatar { get; set; }
    public JsonNode? Claims { get; set; }
    public bool Enabled { get; set; } = true;
}
public sealed record EditMockWechatProfileRequest
{
    public string Id { get; set; } = string.Empty;
    public string OpenId { get; set; } = string.Empty;
    public string Nickname { get; set; } = string.Empty;
    public string? UnionId { get; set; }
    public string? Avatar { get; set; }
    public JsonNode? Claims { get; set; }
    public bool Enabled { get; set; } = true;
}
public sealed record DeleteMockWechatProfileRequest
{
    public string Id { get; set; } = string.Empty;
}

public record CreateMockWechatAuthorizationRequest : IRequest<MockWechatAuthorizationView>
{
    public string RedirectUri { get; set; } = string.Empty;
    public string State { get; set; } = "WechatWeb";
}
public record ConfirmMockWechatAuthorizationRequest : IRequest<MockWechatAuthorizationView>
{
    public string Token { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
}
public record GetMockWechatAuthorizationStatusRequest : IRequest<MockWechatAuthorizationView>
{
    public string Token { get; set; } = string.Empty;
}
public record GetMockWechatAuthorizeProfilesRequest : IRequest<List<MockWechatProfileSummary>>
{
    public string Token { get; set; } = string.Empty;
}

public sealed record ConfirmMockPaymentTransactionRequest
{
    public string Token { get; set; } = string.Empty;
    public MockPaymentTransactionStatusEnum Status { get; set; } = MockPaymentTransactionStatusEnum.Succeeded;
}
