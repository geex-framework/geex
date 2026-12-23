namespace Geex;

/// <summary>原号查无登记且输入在登记前已被拒绝. 不用于渠道拒绝或结果未知.</summary>
public sealed class RequestNotRegisteredException(string requestNo, BusinessException validation)
    : BusinessException(GeexExceptionType.ValidationFailed, validation, validation.Message)
{
    public string RequestNo { get; } = requestNo;
}
