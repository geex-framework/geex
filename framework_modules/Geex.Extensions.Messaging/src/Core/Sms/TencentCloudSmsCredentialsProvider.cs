using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Settings;
using Geex.MultiTenant;

namespace Geex.Extensions.Messaging.Core.Sms;

public class TencentCloudSmsCredentials
{
    public string SecretId { get; init; } = string.Empty;
    public string SecretKey { get; init; } = string.Empty;
    public string SdkAppId { get; init; } = string.Empty;
    public string SignName { get; init; } = string.Empty;
    public string TemplateId { get; init; } = string.Empty;
}

public class TencentCloudSmsCredentialsProvider
{
    private readonly ISettingService _settingService;
    private readonly ICurrentTenant? _currentTenant;

    public TencentCloudSmsCredentialsProvider(ISettingService settingService, ICurrentTenant? currentTenant = null)
    {
        _settingService = settingService;
        _currentTenant = currentTenant;
    }

    public async Task<TencentCloudSmsCredentials> GetCredentialsAsync(CancellationToken cancellationToken = default)
        => await TryGetCredentialsAsync(cancellationToken)
            ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: "腾讯云 SMS 凭证未配置完整");

    internal async Task<TencentCloudSmsCredentials?> TryGetCredentialsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The built-in SMS settings are tenant-scoped only.
        if (_currentTenant is null) return null;
        var tenantCode = _currentTenant.Code;
        var secretId = (await _settingService.GetSetting(MessagingSettings.SmsSecretId, SettingScopeEnumeration.Tenant, tenantCode)).Value?.ToString();
        var secretKey = (await _settingService.GetSetting(MessagingSettings.SmsSecretKey, SettingScopeEnumeration.Tenant, tenantCode)).Value?.ToString();
        var sdkAppId = (await _settingService.GetSetting(MessagingSettings.SmsSdkAppId, SettingScopeEnumeration.Tenant, tenantCode)).Value?.ToString();
        var signName = (await _settingService.GetSetting(MessagingSettings.SmsSignName, SettingScopeEnumeration.Tenant, tenantCode)).Value?.ToString();
        var templateId = (await _settingService.GetSetting(MessagingSettings.SmsTemplateId, SettingScopeEnumeration.Tenant, tenantCode)).Value?.ToString();

        if (string.IsNullOrWhiteSpace(secretId) || string.IsNullOrWhiteSpace(secretKey) ||
            string.IsNullOrWhiteSpace(sdkAppId) || string.IsNullOrWhiteSpace(signName) ||
            string.IsNullOrWhiteSpace(templateId))
        {
            return null;
        }

        return new TencentCloudSmsCredentials
        {
            SecretId = secretId,
            SecretKey = secretKey,
            SdkAppId = sdkAppId,
            SignName = signName,
            TemplateId = templateId,
        };
    }
}
