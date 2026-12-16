using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>
/// Stable keys for the Super Extensions project settings. The same keys register the settings at
/// design time and read their values at runtime.
/// </summary>
public static class SuperExtensionsSettingKeys
{
    public const string Category = "Super.Extensions";

    /// <summary>
    /// Consecutive failures after which an extension is disabled for the rest of the run. Defaults to 10.
    /// </summary>
    public const string FailureThreshold = "Super.Extensions.FailureThreshold";

    /// <summary>
    /// When true, Super Initialize throws if it can't attach, so the job fails unless a Try Catch handles
    /// it. When false (the default), the workflow runs without extensions and one warning is logged.
    /// </summary>
    public const string FailJobOnAttachFailure = "Super.Extensions.FailJobOnAttachFailure";

    /// <summary>
    /// More name fragments that mark an argument or property as secret, separated by commas or semicolons, in
    /// addition to password, pwd, secret, token, key, credential, authorization and cookie.
    /// </summary>
    public const string SensitiveNames = "Super.Extensions.SensitiveNames";

    /// <summary>More full type names whose values are never written, separated by commas or semicolons.</summary>
    public const string SensitiveTypes = "Super.Extensions.SensitiveTypes";

    /// <summary>When true, captured values include output arguments. False (the default): inputs only.</summary>
    public const string CaptureOutputArguments = "Super.Extensions.CaptureOutputArguments";

    /// <summary>The longest value written to telemetry before it is cut and marked. Defaults to 1024.</summary>
    public const string MaxValueLength = "Super.Extensions.MaxValueLength";
}

/// <summary>Reads the Super Extensions project settings at runtime.</summary>
internal static class SuperExtensionsSettings
{
    /// <summary>
    /// The configured failure threshold, or <see cref="ExtensionFailureTracker.DefaultThreshold"/> when the
    /// setting is missing, unreadable or below 1.
    /// </summary>
    public static int ReadFailureThreshold(IActivitiesSettingsReader? reader)
        => ReadPositiveInt(reader, SuperExtensionsSettingKeys.FailureThreshold, ExtensionFailureTracker.DefaultThreshold);

    /// <summary>
    /// The redaction rules: the default sensitive names and types plus the configured ones, and the longest value.
    /// The defaults when the settings are missing or unreadable; the built-in names and types always apply.
    /// </summary>
    public static ValueRedaction ReadRedaction(IActivitiesSettingsReader? reader)
    {
        if (reader is null)
        {
            return ValueRedaction.Default;
        }

        var names = ReadList(reader, SuperExtensionsSettingKeys.SensitiveNames);
        var types = ReadList(reader, SuperExtensionsSettingKeys.SensitiveTypes);
        int maxLength = ReadPositiveInt(reader, SuperExtensionsSettingKeys.MaxValueLength, ValueRedaction.DefaultMaxLength);
        return names.Count == 0 && types.Count == 0 && maxLength == ValueRedaction.DefaultMaxLength
            ? ValueRedaction.Default
            : new ValueRedaction(names, types, maxLength);
    }

    /// <summary>Whether captured values include outputs. False when the setting is missing or unreadable.</summary>
    public static bool ReadCaptureOutputArguments(IActivitiesSettingsReader? reader)
        => ReadBool(reader, SuperExtensionsSettingKeys.CaptureOutputArguments);

    private static int ReadPositiveInt(IActivitiesSettingsReader? reader, string key, int defaultValue)
    {
        if (reader is null)
        {
            return defaultValue;
        }

        try
        {
            if (reader.TryGetValue(key, out int value) && value > 0)
            {
                return value;
            }
            if (reader.TryGetValue(key, out string text) && int.TryParse(text, out var parsed) && parsed > 0)
            {
                return parsed;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // An unreadable setting must not stop the dispatcher from attaching; fall back to the default.
        }

        return defaultValue;
    }

    private static bool ReadBool(IActivitiesSettingsReader? reader, string key)
    {
        if (reader is null)
        {
            return false;
        }

        try
        {
            if (reader.TryGetValue(key, out bool value))
            {
                return value;
            }
            return reader.TryGetValue(key, out string text) && bool.TryParse(text, out var parsed) && parsed;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return false;
        }
    }

    private static IReadOnlyList<string> ReadList(IActivitiesSettingsReader reader, string key)
    {
        try
        {
            if (reader.TryGetValue(key, out string text) && !string.IsNullOrWhiteSpace(text))
            {
                return SplitList(text);
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Unreadable: the built-in names and types still apply.
        }
        return Array.Empty<string>();
    }

    /// <summary>
    /// A list split at commas, semicolons and line breaks, but not inside square brackets, which hold a generic
    /// type's arguments: <c>Ns.Envelope`1[[System.String, System.Private.CoreLib, ...]]</c> stays one entry.
    /// </summary>
    internal static IReadOnlyList<string> SplitList(string text)
    {
        var items = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && c is ',' or ';' or '\n' or '\r')
            {
                Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        Add(text.Substring(start));
        return items;

        void Add(string item)
        {
            item = item.Trim();
            if (item.Length > 0)
            {
                items.Add(item);
            }
        }
    }

    /// <summary>Whether a failed attach should fail the job. False when the setting is missing or unreadable.</summary>
    public static bool ReadFailJobOnAttachFailure(IActivitiesSettingsReader? reader)
        => ReadBool(reader, SuperExtensionsSettingKeys.FailJobOnAttachFailure);
}
