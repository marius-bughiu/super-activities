using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;

namespace Super.Coordination.Activities;

/// <summary>
/// The names of outputs that are refused as secrets. They follow the redaction of Super Extensions, which
/// this package does not need, and the names that the project adds to it.
/// </summary>
internal sealed class SecretNames(string? more = null)
{
    // Super.Extensions defines this project setting.
    internal const string Setting = "Super.Extensions.SensitiveNames";

    // The redaction refuses every name with "key". Business keys belong here, so only these kinds are secrets.
    private static readonly string[] Fragments =
    [
        "password", "pwd", "secret", "token", "credential", "authorization", "cookie",
        "apikey", "privatekey", "accesskey", "sharedkey", "signingkey", "encryptionkey"
    ];

    private readonly string[] _more = [.. (more ?? "").Split([',', ';', '\t', '\r', '\n'])
        .Select(one => one.Trim(' ', '[', ']', '"', '\'')).Where(one => one.Length > 0)];

    internal static SecretNames Of(ActivityContext context)
    {
        string? more = null;
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            if (runtime?.HasFeature(ExecutorFeatureKeys.Settings) == true) runtime.Settings?.TryGetValue(Setting, out more);
        }
        // The fixed names still apply.
        catch (Exception) { }
        return new(more);
    }

    internal bool Match(string name)
    {
        // "api_key" and "API key" are the same name.
        var letters = string.Concat(name.Where(char.IsLetterOrDigit));
        return Fragments.Any(one => letters.Contains(one, StringComparison.OrdinalIgnoreCase)) ||
            _more.Any(one => name.Contains(one, StringComparison.OrdinalIgnoreCase));
    }
}
