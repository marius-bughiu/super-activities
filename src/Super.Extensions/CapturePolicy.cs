using System.Activities;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using UiPath.Activities.Api.Base;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

/// <summary>Filtered argument values with the keyed hashes of the original inputs, for the audit trail.</summary>
internal sealed class FingerprintedArguments(Dictionary<string, object?> values, Dictionary<string, string> hashes)
    : ReadOnlyDictionary<string, object?>(values)
{
    internal string? Hash(string name) => hashes.GetValueOrDefault(name);
}

/// <summary>
/// Which captured argument values a run hands to extensions. Applied by the dispatcher before any extension sees
/// a value:
/// <list type="bullet">
/// <item>All inputs on <see cref="SuperInitialize"/> are excluded, including settings, named assets and credentials.</item>
/// <item>An activity whose display name matches one of the project's <c>excludedLoggedData</c> patterns
/// (<c>project.json</c>, <c>runtimeOptions</c>; UiPath's defaults <c>Private:*</c> and <c>*password*</c> when it
/// can't be read), or whose <c>Private</c> property is true, has no argument values at all.</item>
/// <item>Only In arguments are kept, unless the project asks for outputs too. An InOut argument can carry what the
/// activity wrote, so it counts as an output, and so does an argument whose direction can't be told.</item>
/// <item>An argument whose name is sensitive is dropped, and a value of a sensitive type becomes its marker
/// (see <see cref="ValueRedaction"/>).</item>
/// </list>
/// </summary>
internal sealed class CapturePolicy
{
    /// <summary>UiPath's defaults for <c>excludedLoggedData</c>, used when <c>project.json</c> can't be read.</summary>
    public static readonly IReadOnlyList<string> DefaultExclusions = new[] { "Private:*", "*password*" };

    /// <summary>
    /// The project folder whose <c>project.json</c> a self-hosted run reads. Null by default, so a self-hosted
    /// run uses UiPath's default exclusions. Tests point it at a folder of their own.
    /// </summary>
    internal static Func<string?> SelfHostedProjectDirectory { get; set; } = () => null;

    private static readonly IReadOnlyDictionary<string, object?> Empty =
        new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>());

    private readonly string? _projectDirectory;
    private readonly Lazy<(IReadOnlyList<string> Patterns, Regex[] Compiled)> _exclusions;
    private readonly ConcurrentDictionary<Activity, Plan> _plans = new();

    public CapturePolicy(ValueRedaction redaction, bool captureOutputs, string? projectDirectory)
    {
        Redaction = redaction ?? throw new ArgumentNullException(nameof(redaction));
        CaptureOutputs = captureOutputs;
        _projectDirectory = projectDirectory;
        // Read on first capture only, so a dispatcher that captures nothing never opens project.json.
        _exclusions = new Lazy<(IReadOnlyList<string>, Regex[])>(LoadExclusions, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The rules for this run's project settings, and its <c>project.json</c> in <paramref name="projectDirectory"/>.</summary>
    public static CapturePolicy Create(IActivitiesSettingsReader? settings, string? projectDirectory,
        UiPath.Robot.Activities.Api.IExecutorRuntime? runtime = null)
    {
        var volume = VolumePolicy.Read(settings);
        return new(ValueRedaction.FromSettings(settings), SuperExtensionsSettings.ReadCaptureOutputArguments(settings),
            projectDirectory) { Rules = ActivityRules.Read(settings, runtime)
                .With(volume, (settings as RunConfiguration)?.CaptureLevels ?? CaptureLevels.None)
                .Under(settings as RunConfiguration), Volume = volume };
    }

    internal VolumePolicy Volume { get; private init; } = VolumePolicy.Default;

    internal ActivityRules Rules { get; private init; } = ActivityRules.Empty;

    public ValueRedaction Redaction { get; }

    public bool CaptureOutputs { get; }

    /// <summary>The <c>excludedLoggedData</c> patterns in force.</summary>
    public IReadOnlyList<string> ExcludedPatterns => _exclusions.Value.Patterns;

    /// <summary>The values of <paramref name="arguments"/> that may reach extensions, for <paramref name="activity"/>.</summary>
    public IReadOnlyDictionary<string, object?> Filter(Activity activity, IDictionary<string, object?> arguments,
        bool skipExceptions = false, ActivitySettings? settings = null, bool fingerprints = false)
    {
        if (arguments.Count == 0)
        {
            return Empty;
        }

        var plan = PlanFor(activity);
        if (plan.Excluded)
        {
            return Empty;
        }

        // The arguments are one object: a Key or Name argument that names a secret (an Add To Dictionary's Key, say)
        // withholds the Value argument, as in a {Key, Value} pair, though the Key argument itself is left out. Any
        // argument labels the Value, even one that isn't captured (an InOut Key while outputs aren't).
        bool withholdValue = arguments.Keys.Any(name => name.Equals("Value", StringComparison.OrdinalIgnoreCase) && (CaptureOutputs || plan.Inputs.Contains(name)))
            && Redaction.PairWithholdsValue(arguments);

        // Inspect the entire pair above even when only the Value argument is allowed.
        settings ??= Rules.For(activity);
        var kept = new Dictionary<string, object?>(StringComparer.Ordinal);
        Dictionary<string, string>? hashes = null;
        foreach (var pair in arguments)
        {
            // Throw.Exception and its expression result would otherwise duplicate
            // the fault text, bypassing snapshot message and stack restrictions.
            if (skipExceptions && pair.Value is Exception) continue;
            if (!CaptureOutputs && !plan.Inputs.Contains(pair.Key))
            {
                continue;
            }
            if (!settings.AllowsArgument(pair.Key, Redaction.AllowListOnly))
            {
                Redaction.Count("allow-list");
                continue;
            }
            if (Redaction.ExcludeName(pair.Key))
            {
                continue;
            }
            if (withholdValue && pair.Key.Equals("Value", StringComparison.OrdinalIgnoreCase))
            {
                Redaction.Count("pair");
                kept[pair.Key] = ValueRedaction.RedactedValue;
                continue;
            }

            // Never hand an extension a live object or mutable collection.
            if (Write(activity, pair.Key, pair.Value) is not { } text) continue;
            kept[pair.Key] = text;
            // The written text can be cut or hold a token in place of a detected part, so two different values can
            // look the same there. Only here is the original still at hand.
            if (fingerprints && plan.Inputs.Contains(pair.Key) && Redaction.FingerprintValue(pair.Value) is { } hash)
                (hashes ??= new(StringComparer.Ordinal))[pair.Key] = hash;
        }
        return kept.Count == 0 ? Empty : hashes == null ? new ReadOnlyDictionary<string, object?>(kept) : new FingerprintedArguments(kept, hashes);
    }

    // A masked secret is reported with its place.
    private string? Write(Activity activity, string name, object? value)
    {
        if (!Redaction.KnowsSecrets) return Redaction.TryWrite(value);
        SecretFingerprints.Place = (activity, name);
        try { return Redaction.TryWrite(value); }
        finally { SecretFingerprints.Place = null; }
    }

    internal void Forget(Activity activity)
    {
        _plans.TryRemove(activity, out _);
        Rules.Forget(activity);
    }

    /// <summary>Whether no argument value of this activity may reach extensions.</summary>
    public bool Excludes(Activity activity) => PlanFor(activity).Excluded;

    internal bool IsInput(Activity activity, string name) => PlanFor(activity).Inputs.Contains(name);

    private Plan PlanFor(Activity activity) =>
        _plans.GetOrAdd(activity, static (target, policy) => policy.BuildPlan(target), this);

    private Plan BuildPlan(Activity activity)
    {
        if (activity is ISuppressArgumentCapture || HidesText(activity))
        {
            return new Plan(Excluded: true, Inputs: new HashSet<string>());
        }
        return new Plan(Excluded: false, Inputs: InputNames(activity));
    }

    /// <summary>Whether the project keeps the texts of this step private, by its flag or by its display name.</summary>
    internal bool HidesText(Activity activity) => IsPrivate(activity) || MatchesExclusion(activity.DisplayName ?? string.Empty);

    private bool MatchesExclusion(string displayName)
    {
        foreach (var pattern in _exclusions.Value.Compiled)
        {
            try
            {
                if (pattern.IsMatch(displayName))
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return true; // can't tell: keep the values out
            }
        }
        return false;
    }

    /// <summary>The activity's <c>Private</c> flag (Studio's "Private" checkbox), where the activity exposes one.</summary>
    private static bool IsPrivate(Activity activity)
    {
        try
        {
            var property = activity.GetType().GetProperty("Private", BindingFlags.Public | BindingFlags.Instance);
            return property is not null
                && property.PropertyType == typeof(bool)
                && property.GetIndexParameters().Length == 0
                && property.GetValue(activity) is true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Names of the activity's In arguments: its argument properties, the arguments of a workflow
    /// loaded from XAML (<see cref="DynamicActivity"/>), and argument dictionaries such as Invoke Workflow File's.
    /// </summary>
    internal static HashSet<string> InputNames(Activity activity)
    {
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        if (activity is DynamicActivity dynamic)
        {
            foreach (var property in dynamic.Properties)
            {
                if (property?.Name is { } name && IsInput(DirectionOf(property.Type)))
                {
                    inputs.Add(name);
                }
            }
        }

        foreach (var property in activity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            try
            {
                if (property.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                var type = property.PropertyType;
                if (DirectionOf(type) is { } direction)
                {
                    if (IsInput(direction))
                    {
                        inputs.Add(property.Name);
                    }
                }
                else if (typeof(Argument).IsAssignableFrom(type))
                {
                    if (property.GetValue(activity) is Argument argument && IsInput(argument.Direction))
                    {
                        inputs.Add(property.Name);
                    }
                }
                else if (typeof(IEnumerable<KeyValuePair<string, Argument>>).IsAssignableFrom(type)
                    && property.GetValue(activity) is IEnumerable<KeyValuePair<string, Argument>> arguments)
                {
                    foreach (var pair in arguments)
                    {
                        if (pair.Value is not null && IsInput(pair.Value.Direction))
                        {
                            inputs.Add(pair.Key);
                        }
                    }
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                // A property that can't be read can't vouch for an input; its arguments stay out.
            }
        }
        return inputs;
    }

    private static ArgumentDirection? DirectionOf(Type? type)
    {
        if (type is null)
        {
            return null;
        }
        if (typeof(InArgument).IsAssignableFrom(type))
        {
            return ArgumentDirection.In;
        }
        if (typeof(InOutArgument).IsAssignableFrom(type))
        {
            return ArgumentDirection.InOut;
        }
        if (typeof(OutArgument).IsAssignableFrom(type))
        {
            return ArgumentDirection.Out;
        }
        return null;
    }

    private static bool IsInput(ArgumentDirection? direction)
        => direction is ArgumentDirection.In;

    private (IReadOnlyList<string>, Regex[]) LoadExclusions()
    {
        var patterns = ReadExcludedLoggedData(_projectDirectory);
        var compiled = patterns.Select(Compile).ToArray();
        return (patterns, compiled);
    }

    /// <summary>A UiPath <c>excludedLoggedData</c> pattern: <c>*</c> is any run of characters, <c>?</c> one, case ignored.</summary>
    internal static Regex Compile(string pattern)
        => new(
            "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline,
            TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// <c>runtimeOptions.excludedLoggedData</c> from <c>project.json</c> in <paramref name="projectDirectory"/>, or
    /// <see cref="DefaultExclusions"/> when there's no folder, no file, no such entry, or the file can't be read.
    /// An empty list in the file is honoured: the project logs every activity's values.
    /// </summary>
    internal static IReadOnlyList<string> ReadExcludedLoggedData(string? projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory))
        {
            return DefaultExclusions;
        }

        string path = Path.Combine(projectDirectory, "project.json");
        try
        {
            if (!File.Exists(path))
            {
                return DefaultExclusions;
            }

            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("runtimeOptions", out var options)
                && options.ValueKind == JsonValueKind.Object
                && options.TryGetProperty("excludedLoggedData", out var excluded)
                && excluded.ValueKind == JsonValueKind.Array)
            {
                return excluded.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()!)
                    .Where(p => p.Length > 0)
                    .ToArray();
            }
            return DefaultExclusions;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D012",
                $"could not read excludedLoggedData from {path} ({ex.GetType().Name}: {ExceptionGuard.SafeMessage(ex)}), so UiPath's defaults apply: {string.Join(", ", DefaultExclusions)}.",
                TraceEventType.Warning);
            return DefaultExclusions;
        }
    }

    private sealed record Plan(bool Excluded, HashSet<string> Inputs);
}
