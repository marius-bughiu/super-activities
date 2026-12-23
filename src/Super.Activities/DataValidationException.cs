using System.Runtime.Serialization;

namespace Super.Activities;

/// <summary>
/// Reports invalid data in projects without UiPath.Core.BusinessRuleException. The message lists the problems.
/// Retry With Backoff and Poll Until treat it as a business exception. REFramework does not.
/// </summary>
[Serializable]
public sealed class DataValidationException : Exception
{
    internal DataValidationException(string message, IReadOnlyList<DataValidationError> errors) : base(message) => Errors = errors;

    /// <summary>Every problem, also those that the message leaves out.</summary>
    public IReadOnlyList<DataValidationError> Errors { get; }

    // CoreWF saves the exception with the workflow if a Catch waits for a bookmark.
    private DataValidationException(SerializationInfo info, StreamingContext context) : base(info, context) =>
        Errors = (DataValidationError[])info.GetValue(nameof(Errors), typeof(DataValidationError[]))!;

    /// <summary>Keeps the problems when a host persists a Catch handler.</summary>
    public override void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        base.GetObjectData(info, context);
        info.AddValue(nameof(Errors), Errors.ToArray());
    }
}
