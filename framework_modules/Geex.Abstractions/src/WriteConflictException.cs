using HotChocolate;

namespace Geex;

public enum WriteConflictReason
{
    DuplicateValue,
    SelectionChanged,
    RevisionChanged
}

/// <summary>Machine-readable recovery hints for a rejected business write.</summary>
public sealed class WriteConflictException(WriteConflictReason reason, string message, string? field = null)
    : BusinessException(GeexExceptionType.Conflict, message: message)
{
    public WriteConflictReason Reason { get; } = reason;
    public string? Field { get; } = field;

    internal IError ToError(IError error) => Format(error, Reason, LogMessage, Field);

    public static IError Format(IError error, WriteConflictReason reason, string message, string? field = null)
    {
        var result = ErrorBuilder.FromError(error.RemoveExtensions()).SetMessage(message)
            .SetCode(GeexExceptionType.Conflict.Value).SetExtension("reason", reason.ToString());
        if (field != null) result.SetExtension("field", field);
        return result.Build();
    }
}
