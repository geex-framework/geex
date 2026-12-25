using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Settings;

namespace Geex.Extensions.Authentication;

public class AuthenticationSettings : SettingDefinition
{
    public static AuthenticationSettings RequirePasswordLoginCaptcha { get; } = new();

    private AuthenticationSettings() : base(
        "AuthenticationRequirePasswordLoginCaptcha",
        [SettingScopeEnumeration.Global, SettingScopeEnumeration.Tenant],
        "密码登录图片验证码",
        defaultValue: JsonValue.Create(false),
        valueFormat: SettingValueFormat.Json)
    {
    }

    public override Task<JsonNode?> ValidateAndNormalizeAsync(JsonNode? value, IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        if (value is not JsonValue json || !json.TryGetValue<bool>(out _))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "密码登录图片验证码须为布尔值.");
        return Task.FromResult(value);
    }

    public static async Task<bool> IsPasswordLoginCaptchaRequiredAsync(IUnitOfWork uow)
    {
        var settings = uow.GetSettingService();
        if (settings == null) return false;
        var setting = await settings.GetSetting(RequirePasswordLoginCaptcha);
        return setting.Value is JsonValue json && json.TryGetValue<bool>(out var required) && required;
    }
}
