using System.Text.Json.Nodes;
using Geex.Extensions.Mocking.Requests;
using Geex.Storage;
using Geex.Validation;
using MongoDB.Entities;

namespace Geex.Extensions.Mocking.Core.Entities;

public partial class MockWechatProfile : Entity<MockWechatProfile>, IRevisioned
{
    public MockWechatProfile(CreateMockWechatProfileRequest request, IUnitOfWork uow)
        : this(request.OpenId, request.Nickname, request.UnionId, request.Avatar, request.Claims, request.Enabled)
    {
        uow.Attach(this);
    }

    public MockWechatProfile(string openId, string nickname, string? unionId = null, string? avatar = null, JsonNode? claims = null, bool enabled = true)
    {
        OpenId = openId;
        Nickname = nickname;
        UnionId = unionId;
        Avatar = avatar;
        Claims = claims;
        Enabled = enabled;
    }

    public string Revision { get => field ?? ""; set; } = "";
    public string OpenId { get; private set; }
    public string? UnionId { get; private set; }
    public string Nickname { get; private set; }
    public string? Avatar { get; private set; }
    public JsonNode? Claims { get; private set; }
    public bool Enabled { get; private set; }

    public void Update(EditMockWechatProfileRequest request)
    {
        if (request.Id != Id)
            throw new WriteConflictException(WriteConflictReason.SelectionChanged, "编辑对象与所选微信模拟档案不一致, 请重新选择.");
        this.RequireRevision(request.Revision);
        OpenId = request.OpenId;
        Nickname = request.Nickname;
        UnionId = request.UnionId;
        Avatar = request.Avatar;
        Claims = request.Claims;
        Enabled = request.Enabled;
    }

    internal static MockWechatProfile Find(IUnitOfWork work, string id) =>
        work.Query<MockWechatProfile>().FirstOrDefault(x => x.Id == id)
        ?? throw new BusinessException(GeexExceptionType.NotFound, message: "Mock WeChat profile not found.");

    public void SetEnabled(bool enabled, string revision)
    {
        this.RequireRevision(revision);
        Enabled = enabled;
    }

    public Dictionary<string, string> ToUserInfoDictionary()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["openid"] = OpenId,
            ["nickname"] = Nickname,
        };
        if (!string.IsNullOrWhiteSpace(UnionId))
        {
            result["unionid"] = UnionId;
        }
        if (!string.IsNullOrWhiteSpace(Avatar))
        {
            result["avatar"] = Avatar!;
        }

        if (Claims is JsonObject claimObject)
        {
            foreach (var (key, value) in claimObject)
            {
                if (value is null)
                {
                    continue;
                }

                result[key] = value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var stringValue)
                    ? stringValue
                    : value.ToJsonString();
            }
        }

        return result;
    }

    public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(OpenId))
        {
            return Task.FromResult(new ValidationResult("OpenId is required.", new[] { nameof(OpenId) }));
        }

        if (string.IsNullOrWhiteSpace(Nickname))
        {
            return Task.FromResult(new ValidationResult("Nickname is required.", new[] { nameof(Nickname) }));
        }

        return Task.FromResult(ValidationResult.Success);
    }
}
