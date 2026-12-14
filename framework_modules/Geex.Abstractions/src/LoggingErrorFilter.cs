using Geex.Validation;
using HotChocolate;
using Microsoft.Extensions.Logging;
using MongoDB.Entities.Exceptions;

namespace Geex
{
    public class LoggingErrorFilter : IErrorFilter
    {
        public LoggingErrorFilter(ILoggerFactory? loggerFactory)
        {
            LoggerFactory = loggerFactory;
        }

        public ILoggerFactory LoggerFactory { get; }

        public IError OnError(IError error)
        {
            if (error.Exception != default)
            {
                if (error.Exception?.TargetSite?.DeclaringType != default)
                {
                    var logger = LoggerFactory.CreateLogger(error.Exception.TargetSite.DeclaringType.FullName);
                    logger.LogException(error.Exception);
                }
                else
                {
                    var logger = LoggerFactory.CreateLogger("Null");
                    logger.LogException(error.Exception);
                }
            }
            return error.Exception switch
            {
                BusinessException validation when validation.ExceptionCode == GeexExceptionType.ValidationFailed.Value =>
                    error.RemoveExtensions().WithMessage(validation.Message).WithCode(ValidateRule.ValidationErrorCode),
                RevisionConflictException conflict =>
                    error.RemoveExtensions().WithMessage(conflict.Message).WithCode(GeexExceptionType.Conflict.Value),
                Volo.Abp.UserFriendlyException validation =>
                    error.RemoveExtensions().WithMessage(validation.Message).WithCode(ValidateRule.ValidationErrorCode),
                BusinessException denied when denied.ExceptionCode == GeexExceptionType.Forbidden.Value =>
                    error.RemoveExtensions().WithMessage(denied.Message).WithCode(ErrorCodes.Authentication.NotAuthorized),
                _ => error
            };
        }
    }
}
