using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>
/// Stable keys for the Super Extensions project settings. The same keys register the settings at
/// design time and read their values at runtime.
/// </summary>
public static class SuperExtensionsSettingKeys
{
    /// <summary>Studio category for shared extension and capture settings.</summary>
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

    /// <summary>Full names of extension types the project allows. Blank allows all declared extensions.</summary>
    public const string AllowedExtensionTypes = "Super.Extensions.AllowedExtensionTypes";

    /// <summary>Ordered JSON rules for individual activity definitions. Blank keeps the run defaults.</summary>
    public const string ActivityRules = "Super.Extensions.ActivityRules";

    /// <summary>JSON filters, sampling and limits for automatic activity telemetry.</summary>
    public const string VolumePolicy = "Super.Extensions.VolumePolicy";

    /// <summary>
    /// When true (the default), a job without a caller's trace uses its job key as the trace ID. When false,
    /// the ID is random.
    /// </summary>
    public const string TraceIdFromJobKey = "Super.Extensions.TraceIdFromJobKey";

    /// <summary>
    /// When a workflow without Super Initialize attaches by itself. It must contain an activity of a package that
    /// uses Super Extensions, such as Super Scope. Linked (the default) requires a trace context from the caller in the <c>in_TraceParent</c> argument. Always and Never
    /// do not look at the caller.
    /// </summary>
    public const string AutomaticAttach = "Super.Extensions.AutomaticAttach";

    /// <summary>
    /// Level for every activity of a run, above Set Capture Level and the activity rules. Usually set per process
    /// with SUPER_EXTENSIONS_CAPTURE_LEVEL or an asset reference. Blank keeps the workflow's own levels.
    /// </summary>
    public const string CaptureLevel = "Super.Extensions.CaptureLevel";

    /// <summary>
    /// When true, Inject Fault raises its faults and the flight recorder keeps the whole run. Only Project
    /// Settings can turn it on. False by default. Never publish a production process with it.
    /// </summary>
    public const string TestProfile = "Super.Extensions.TestProfile";

    /// <summary>Shared JSON proxy, TLS and timeout settings for outgoing HTTP requests.</summary>
    public const string OutboundHttp = "Super.Extensions.OutboundHttp";

    /// <summary>Credential asset reference or secure workflow input for an explicit HTTP proxy.</summary>
    public const string ProxyPassword = "Super.Extensions.ProxyPassword";

    /// <summary>JSON policy with a public id, mask/drop/hmac mode and optional allow-lists and patterns.</summary>
    public const string RedactionPolicy = "Super.Extensions.RedactionPolicy";

    /// <summary>Reference to a credential asset holding a base64-encoded 32-byte HMAC key.</summary>
    public const string RedactionHmacKey = "Super.Extensions.RedactionHmacKey";

    /// <summary>
    /// When true, AI records contain a short redacted preview of the text that a call sent and received. False
    /// (the default): only its keyed hash.
    /// </summary>
    public const string AiPreviews = "Super.Extensions.AiPreviews";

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

    internal static bool TryParseAutomaticAttach(string text, out AutomaticAttach mode)
    {
        // Enum.TryParse also accepts numbers.
        mode = AutomaticAttach.Never;
        foreach (var value in Enum.GetValues<AutomaticAttach>())
            if (value.ToString().Equals(text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                mode = value;
                return true;
            }
        return false;
    }

    /// <summary>
    /// Null means the project has no allow-list. A supplied list must match a type's full name exactly.
    /// An unreadable setting or a nonblank list containing no names allows no extensions.
    /// </summary>
    internal static IReadOnlySet<string>? ReadAllowedExtensionTypes(IActivitiesSettingsReader? reader)
    {
        try
        {
            if (reader is null || !reader.TryGetValue(SuperExtensionsSettingKeys.AllowedExtensionTypes, out string text)
                || string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            return SplitList(text, typeNames: true).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D013", "Could not read Allowed extension types. Super will skip extension discovery for this run.",
                System.Diagnostics.TraceEventType.Warning);
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Read the policy, sensitive names and types and longest value. Invalid policies block delivery.
    /// The built-in names and types always apply.
    /// </summary>
    public static ValueRedaction ReadRedaction(IActivitiesSettingsReader? reader)
    {
        if (reader is null)
        {
            return ValueRedaction.Default;
        }

        var names = ReadList(reader, SuperExtensionsSettingKeys.SensitiveNames, typeNames: false);
        var types = ReadList(reader, SuperExtensionsSettingKeys.SensitiveTypes, typeNames: true);
        int maxLength = ReadPositiveInt(reader, SuperExtensionsSettingKeys.MaxValueLength, ValueRedaction.DefaultMaxLength);
        return ValueRedaction.Create(reader, names, types, maxLength);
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

    private static IReadOnlyList<string> ReadList(IActivitiesSettingsReader reader, string key, bool typeNames)
    {
        try
        {
            if (reader.TryGetValue(key, out string text) && !string.IsNullOrWhiteSpace(text))
            {
                return SplitList(text, typeNames);
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Unreadable: the built-in names and types still apply.
        }
        return Array.Empty<string>();
    }

    /// <summary>
    /// A list as typed in Studio: a JSON array of strings, or entries split at commas, semicolons, tabs and line
    /// breaks, with quotes around an entry dropped. Type names aren't split inside square brackets, which hold a
    /// generic type's arguments: <c>Ns.Envelope`1[[System.String, System.Private.CoreLib, ...]]</c> stays one
    /// entry. Names have no brackets, so stray ones are dropped too.
    /// </summary>
    internal static IReadOnlyList<string> SplitList(string text, bool typeNames)
    {
        var items = new List<string>();
        string trimmed = text.Trim();
        if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
        {
            try
            {
                if (System.Text.Json.JsonSerializer.Deserialize<string?[]>(trimmed) is { } array)
                {
                    foreach (var entry in array)
                    {
                        Add(entry ?? string.Empty);
                    }
                    return items;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Not a JSON array: split as text, below.
            }
        }

        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '[' && typeNames)
            {
                depth++;
            }
            else if (c == ']' && typeNames)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && c is ',' or ';' or '\t' or '\n' or '\r')
            {
                Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        Add(text.Substring(start));
        return items;

        void Add(string item)
        {
            item = item.Trim().Trim('"', '\'').Trim();
            if (!typeNames)
            {
                item = item.Trim('[', ']', '"', '\'').Trim();
            }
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
