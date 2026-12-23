using Super.Shared;

namespace Super.Activities;

/// <summary>Builds the texts that reach logs and queue items.</summary>
internal static class ValidationReport
{
    // More lines would flood the log entry and the queue item that receive the message.
    internal const int MaxProblems = 50;
    internal const string NoBusinessException = $"This project has no {BusinessFailure.TypeName}. REFramework treats this error as a system exception and can retry the item. " +
        "Install a compatible UiPath.System.Activities package to raise a business exception.";

    // Values are written only on request. A missing one has nothing to show.
    internal static string Message(string message, bool includeValues, params object?[] values) =>
        includeValues && !Array.TrueForAll(values, ValueReader.IsBlank)
            ? $"{message} Value: {string.Join(", ", values.Select(ValueText.Describe))}." : message;

    internal static Exception Failure(string activity, IReadOnlyList<DataValidationError> errors)
    {
        var lines = new List<string> { $"{activity} found {errors.Count} {(errors.Count == 1 ? "problem" : "problems")}." };
        lines.AddRange(errors.Take(MaxProblems).Select(error => error.ToString()));
        if (errors.Count > MaxProblems) lines.Add($"Errors lists {errors.Count - MaxProblems} more.");
        var report = string.Join(Environment.NewLine, lines);
        return BusinessFailure.TryCreate(report) ?? new DataValidationException(report + Environment.NewLine + NoBusinessException, errors);
    }
}
