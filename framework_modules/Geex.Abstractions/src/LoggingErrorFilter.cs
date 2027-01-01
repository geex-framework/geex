using System.Linq;
using Geex.Validation;
using HotChocolate;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;

namespace Geex
{
    public class LoggingErrorFilter : IErrorFilter
    {
        private readonly bool _legacyDuplicateFailures;

        public LoggingErrorFilter(ILoggerFactory? loggerFactory, LegacyIdentityBehaviorOptions? legacy = null)
        {
            LoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
            _legacyDuplicateFailures = legacy?.Enabled == true;
        }

        public ILoggerFactory LoggerFactory { get; }

        private static IError Duplicate(IError error) =>
            error.RemoveExtensions().WithMessage("记录已存在, 请刷新后核对.").WithCode(GeexExceptionType.Conflict.Value);

        public IError OnError(IError error)
        {
            if (error.Exception is { } exception)
            {
                var category = exception.TargetSite?.DeclaringType?.FullName ?? "Null";
                LoggerFactory.CreateLogger(category).LogException(exception);
            }
            return error.Exception switch
            {
                RequestNotRegisteredException { InnerException: WriteConflictException conflict } rejected =>
                    ErrorBuilder.FromError(conflict.ToError(error))
                        .SetExtension("unregisteredRequestNo", rejected.RequestNo).Build(),
                RequestNotRegisteredException rejected =>
                    ErrorBuilder.FromError(error.RemoveExtensions()).SetMessage(rejected.Message)
                        .SetCode(rejected.ExceptionCode == GeexExceptionType.Conflict.Value
                            ? GeexExceptionType.Conflict.Value : ValidateRule.ValidationErrorCode)
                        .SetExtension("unregisteredRequestNo", rejected.RequestNo).Build(),
                BusinessException validation when validation.ExceptionCode == GeexExceptionType.ValidationFailed.Value =>
                    error.RemoveExtensions().WithMessage(validation.Message).WithCode(ValidateRule.ValidationErrorCode),
                BusinessException missing when missing.ExceptionCode == GeexExceptionType.NotFound.Value =>
                    error.RemoveExtensions().WithMessage(missing.LogMessage).WithCode(missing.ExceptionCode),
                WriteConflictException rejected => rejected.ToError(error),
                BusinessException conflict when conflict.ExceptionCode == GeexExceptionType.Conflict.Value =>
                    error.RemoveExtensions().WithMessage(conflict.LogMessage).WithCode(conflict.ExceptionCode),
                MongoCommandException { Code: 112 } or MongoWriteException { WriteError.Code: 112 } or OptimisticConcurrencyException =>
                    WriteConflictException.Format(error, WriteConflictReason.RevisionChanged, "数据已发生变化, 请刷新后重试."),
                MongoBulkWriteException { WriteConcernError: null, WriteErrors.Count: > 0 } batch
                    when !_legacyDuplicateFailures && batch.WriteErrors.All(item => item.Category == ServerErrorCategory.DuplicateKey) => Duplicate(error),
                MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey } when !_legacyDuplicateFailures => Duplicate(error),
                RevisionConflictException conflict =>
                    WriteConflictException.Format(error, WriteConflictReason.RevisionChanged, conflict.Message),
                Volo.Abp.UserFriendlyException validation =>
                    error.RemoveExtensions().WithMessage(validation.Message).WithCode(ValidateRule.ValidationErrorCode),
                BusinessException denied when denied.ExceptionCode == GeexExceptionType.Forbidden.Value =>
                    error.RemoveExtensions().WithMessage(denied.Message).WithCode(ErrorCodes.Authentication.NotAuthorized),
                _ => error
            };
        }
    }
}
