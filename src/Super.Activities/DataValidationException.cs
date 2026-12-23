namespace Super.Activities;

/// <summary>
/// Reports invalid data in projects without UiPath.Core.BusinessRuleException. The message lists the problems.
/// Retry With Backoff and Poll Until treat it as a business exception. REFramework does not.
/// </summary>
public sealed class DataValidationException : Exception
{
    internal DataValidationException(string message, IReadOnlyList<DataValidationError> errors) : base(message) => Errors = errors;

    /// <summary>Every problem, also those that the message leaves out.</summary>
    public IReadOnlyList<DataValidationError> Errors { get; }
}
