namespace Super.Guardrails.Activities;

/// <summary>
/// Optional, trusted secondary detector. Supply it to Screen Prompt Injection or
/// register it on the workflow host. No provider is installed by default.
/// </summary>
public interface IPromptClassifier
{
    /// <summary>
    /// Returns a risk score between zero and one. The classifier receives raw text.
    /// Bound execution time, avoid logging and respect the caller's data policy.
    /// An exception or an invalid score flags the input.
    /// </summary>
    double Score(string text);
}
