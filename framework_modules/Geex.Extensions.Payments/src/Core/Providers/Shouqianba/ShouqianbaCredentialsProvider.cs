using Geex.Extensions.Settings;

namespace Geex.Extensions.Payments.Core.Providers.Shouqianba;

public class ShouqianbaCredentialsProvider(ISettingService settingService)
{
    public async Task<ShouqianbaCredentials> GetCredentialsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = await settingService.GetTenantSettings();
        string? Read(PaymentsSettings name) => settings.FirstOrDefault(x => x.Name == name)?.Value?.ToString();

        var terminal = Read(PaymentsSettings.TerminalSn);
        var key = Read(PaymentsSettings.TerminalKey);
        if (string.IsNullOrWhiteSpace(terminal) || string.IsNullOrWhiteSpace(key))
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: "请为当前租户配置收钱吧终端号 PaymentsTerminalSn 和密钥 PaymentsTerminalKey.");

        return new ShouqianbaCredentials
        {
            TerminalSn = terminal,
            TerminalKey = key,
            Operator = Read(PaymentsSettings.Operator),
            PrecreatePayway = Read(PaymentsSettings.PrecreatePayway),
        };
    }
}
