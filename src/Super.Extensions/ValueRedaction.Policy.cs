using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Super.Shared;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

#pragma warning disable SUPEREXP001
public sealed partial class ValueRedaction : IRedactionPolicy
{
    /// <summary>
    /// The time for all searches in one value or name. A value can have thousands of texts, and a slow pattern can take its whole
    /// limit for each of them. The getters and formatters of the workflow in between do not count.
    /// </summary>
    internal TimeSpan SearchLimit { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The clock for <see cref="SearchLimit"/>, in ticks of <see cref="Stopwatch"/>. A test can count searches with it.</summary>
    internal Func<long> Clock { get; set; } = Stopwatch.GetTimestamp;

    // Every method that looks at a value or name from outside begins with one. All checks of the value belong inside.
    private readonly ref struct SearchTime
    {
        [ThreadStatic] private static TimeSpan? _left;
        private readonly bool _isOuter;

        internal SearchTime(ValueRedaction policy)
        {
            // A value inside another one has no time of its own.
            _isOuter = _left == null;
            _left ??= policy.SearchLimit;
        }

        public void Dispose()
        {
            if (_isOuter) _left = null;
        }

        // Like the detectors, this withholds a text that it cannot check.
        internal static IReadOnlyList<RedactionMatch> Find(ValueRedaction policy, string text)
        {
            var left = _left.GetValueOrDefault();
            if (left <= TimeSpan.Zero) return text.Length == 0 ? Array.Empty<RedactionMatch>() : new RedactionMatch[] { new("limit", 0, text.Length) };
            long start = policy.Clock();
            var matches = policy.Rules.Detectors.Find(text, left);
            _left = left - TimeSpan.FromSeconds((policy.Clock() - start) / (double)Stopwatch.Frequency);
            return matches;
        }

        internal static IReadOnlyList<RedactionMatch>? FindSecrets(ValueRedaction policy, SecretFingerprints secrets, string text)
        {
            var left = _left.GetValueOrDefault();
            long start = policy.Clock(), end = (long)(left.TotalSeconds * Stopwatch.Frequency);
            var matches = secrets.Find(text, () => policy.Clock() - start >= end);
            _left = left - TimeSpan.FromSeconds((policy.Clock() - start) / (double)Stopwatch.Frequency);
            return matches;
        }
    }

    private SecretFingerprints? _secrets;
    /// <summary>Whether this run has read a secret that every text must not repeat.</summary>
    internal bool KnowsSecrets => _secrets is { IsEmpty: false };

    private static ValueRedaction ForReader(IActivitiesSettingsReader reader)
    {
        var policy = SuperExtensionsSettings.ReadRedaction(reader);
        // Create returns a policy of its own for each RunConfiguration, so no other run sees these values.
        if (reader is RunConfiguration run) policy._secrets = run.Secrets;
        return policy;
    }

    private RedactionSettings Rules { get; init; } = RedactionSettings.Default;
    private ConcurrentDictionary<string, long>? Totals { get; init; } = new(StringComparer.Ordinal);
    private int _reported;

    // Queue admission sees the very same immutable strings as the producer.
    // Recognize only our own newly allocated results by reference. Never trust a
    // marker in caller input or retain the workflow, its credentials or the text.
    private static readonly ConditionalWeakTable<string, object> Prepared = new();
    private readonly object _stamp = new();

    private bool AlreadyPrepared(string text) => Prepared.TryGetValue(text, out var stamp) &&
        (ReferenceEquals(stamp, _stamp) || ReferenceEquals(this, Default));

    private string PreparedResult(string output)
    {
        Prepared.Add(output, _stamp);
        return output;
    }

    // Called only for a freshly serialized, typed companion record whose variable
    // text was already filtered by this policy. Running detectors on the entire
    // document would rewrite schema keys, numbers and previously masked values.
    // A caller-supplied event of the same name receives no exemption.
    internal string PrepareRecord(string json) => PreparedResult(json);

    internal static ValueRedaction Create(IActivitiesSettingsReader reader, IReadOnlyList<string> names,
        IReadOnlyList<string> types, int maxLength)
    {
        var rules = RedactionSettings.Read(reader);
        // Never accumulate counts in the shared, out-of-workflow default.
        if (reader is not RunConfiguration && rules == RedactionSettings.Default &&
            names.Count == 0 && types.Count == 0 && maxLength == DefaultMaxLength) return Default;
        return new ValueRedaction(names, types, maxLength) { Rules = rules };
    }

    /// <summary>The public identifier of the active policy.</summary>
    public string Id => Rules.Id;
    /// <summary>Whether unlisted captured arguments and explicit properties are withheld.</summary>
    public bool AllowListOnly => Rules.AllowListOnly;
    /// <summary>Detector counts for this binding. The shared default does not collect counts.</summary>
    public IReadOnlyDictionary<string, long> Counts => Totals == null
        ? new Dictionary<string, long>() : new Dictionary<string, long>(Totals, StringComparer.Ordinal);

    internal void Count(string detector) => Totals?.AddOrUpdate(detector, 1, static (_, count) => count + 1);

    /// <summary>Whether a text is a GUID in its usual form. Its random digits can satisfy Luhn, so an ID field keeps it.</summary>
    internal static bool IsId([NotNullWhen(true)] string? value) => Guid.TryParseExact(value, "D", out _);

    // The last check also covers direct producers that bypass activity capture.
    // Keep an unchanged immutable event intact, including its original timestamp.
    internal SinkEvent? Prepare(SinkEvent item)
    {
        string? name = RedactEventName(item.Name);
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (item.Properties.Count == 0) return name == item.Name ? item : new(name, null, item.EventTime);

        Dictionary<string, string>? copy = null;
        bool withhold = item.Properties.Any(p => IsLabelName(p.Key) && p.Value != null && LabelValueHides(p.Value));
        foreach (var (key, value) in item.Properties)
        {
            if ((key is TelemetryConventions.JobKey or TelemetryConventions.WorkflowInstanceId or "WorkflowInstanceId"
                    or TelemetryConventions.OrganizationId or TelemetrySchema.Prefix + "job.provenance.id" && IsId(value)) ||
                (key is TelemetryConventions.TraceId or "OperationId" && Guid.TryParseExact(value, "N", out _)) ||
                PolicyFields.IsValid(key, value)) continue;
            string? text = value == null || ExcludeName(key) ? null :
                withhold && IsValueName(key) ? RedactedValue : Redact(value);
            if (text != null && text == value) continue;
            copy ??= new(item.Properties, StringComparer.Ordinal);
            if (text == null) copy.Remove(key);
            else copy[key] = text;
        }
        return copy == null && name == item.Name ? item : new(name, copy ?? item.Properties, item.EventTime);
    }

    internal static void Report(RunConfiguration? run)
    {
        if (run?.Runtime == null || !_forSettings.TryGetValue(run, out var policy) ||
            Interlocked.Exchange(ref policy._reported, 1) != 0) return;
        var counts = policy.Counts;
        var summary = counts.Count == 0 ? "none" : string.Join(", ",
            counts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        RuntimeScope.LogTo(run.Runtime, run.Scrub($"redaction policy={policy.Id} counts={summary}"), TraceEventType.Verbose);
    }

    /// <summary>
    /// Mask or tokenize detected substrings in untruncated text. Null means omit the field.
    /// For named or structured data, use the argument and property formatters instead.
    /// </summary>
    public string? Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Rules == RedactionSettings.Blocked) return null;
        if (AlreadyPrepared(text)) return text;
        using var time = new SearchTime(this);
        return RedactPlain(RenderText(text));
    }

    /// <summary>
    /// Filter one event name. In drop mode, a match anywhere in a structured name
    /// rejects the whole event, even when the matched text was escaped inside JSON.
    /// </summary>
    public string? RedactEventName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Rules.Mode != "drop" || !LooksLikeJson(text)) return Redact(text);
        using var time = new SearchTime(this);
        if (RedactPlain(text) == null) return null;
        var rendered = RedactJsonText(text, null, 0, out bool filtered);
        return filtered ? null : RedactPlain(rendered);
    }

    private string? RedactPlain(string text)
    {
        if (Rules == RedactionSettings.Blocked) return null;
        // This is also the common path for decoded JSON values and property
        // names. Check before masking or clipping can split a credential.
        text = ScrubResolvedValue(text);
        if (AlreadyPrepared(text)) return text;
        bool masked = false;
        // The detectors withhold a longer text as a whole.
        if (_secrets is { IsEmpty: false } secrets && text.Length <= MaxJsonTextLength)
        {
            if (SearchTime.FindSecrets(this, secrets, text) is not { } repeated)
            {
                Count("limit");
                return Rules.Mode == "drop" ? null : RedactedValue;
            }
            if (repeated.Count > 0)
            {
                Count(SecretFingerprints.Detector);
                secrets.Report();
                if (Rules.Mode == "drop") return null;
                text = SecretFingerprints.Replace(text, repeated);
                masked = true;
            }
        }
        var matches = SearchTime.Find(this, text);
        if (matches.Count == 0) return masked ? PreparedResult(text) : text;
        for (int i = 0; i < matches.Count; i++) Count(matches[i].Detector);
        if (Rules.Mode == "drop") return null;
        if (matches[0].Detector == "limit") return RedactedValue;
        return PreparedResult(Rules.Credential is { } key ? Hash(text, matches, key) : RedactedText.Replace(text, matches));
    }

    /// <summary>The keyed hash of a whole text, or null without an HMAC credential. Same form as Hash for Join.</summary>
    internal string? Fingerprint(string text) =>
        Rules.Credential is { } key && Token(key, text) is var token && token != RedactedValue ? token : null;

    /// <summary>
    /// The keyed hash of a value as an activity received it, before any filter or length limit. Null for a value
    /// without a text of its own, such as a list or a table, and for a text that repeats a credential of this run.
    /// </summary>
    internal string? FingerprintValue(object? value)
    {
        if (Rules.Credential == null || value == null) return null;
        var type = value.GetType();
        if (value is not string && !type.IsEnum && !IsPlainValue(type) || KindOf(type) == Kind.Sensitive) return null;
        string text = value as string ?? Render(value, serializeObjects: false);
        bool discloses = RuntimeScope.Settings is RunConfiguration settings && settings.Scrub(text, credentialsOnly: true) != text;
        // A hash of a secret would let somebody check a guess.
        discloses = discloses || _secrets?.Contains(text) == true;
        return text.Length > 0 && !discloses ? Fingerprint(text) : null;
    }

    private static string Hash(string text, IReadOnlyList<RedactionMatch> matches, ConfigurationValue key) =>
        RedactedText.Replace(text, matches, match => Token(key, text.AsSpan(match.Index, match.Length)));

    private static string Token(ConfigurationValue credential, ReadOnlySpan<char> value)
    {
        Span<byte> key = stackalloc byte[Pseudonym.KeySize];
        try { return Pseudonym.TryReadKey(credential.GetValue(), key) ? Pseudonym.Create(key, value) : RedactedValue; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
#pragma warning restore SUPEREXP001
