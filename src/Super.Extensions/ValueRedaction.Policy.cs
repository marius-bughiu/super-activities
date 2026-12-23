using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

#pragma warning disable SUPEREXP001
public sealed partial class ValueRedaction : IRedactionPolicy
{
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
            // Random decimal substrings within framework GUIDs can satisfy Luhn.
            if ((key is TelemetryConventions.JobKey or TelemetryConventions.WorkflowInstanceId or "WorkflowInstanceId"
                    or TelemetrySchema.Prefix + "job.provenance.id" &&
                 Guid.TryParseExact(value, "D", out _)) ||
                (key is TelemetryConventions.TraceId or "OperationId" && Guid.TryParseExact(value, "N", out _))) continue;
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
        var matches = Rules.Detectors.Find(text);
        if (matches.Count == 0) return text;
        for (int i = 0; i < matches.Count; i++) Count(matches[i].Detector);
        if (Rules.Mode == "drop") return null;
        if (matches[0].Detector == "limit") return RedactedValue;

        var result = new StringBuilder(text.Length);
        int start = 0;
        for (int i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            result.Append(text, start, match.Index - start);
            result.Append(Rules.Credential is { } key
                ? Token(key, text.AsSpan(match.Index, match.Length)) : match.Mask(text));
            start = match.Index + match.Length;
        }
        return PreparedResult(result.Append(text, start, text.Length - start).ToString());
    }

    private static string Token(ConfigurationValue credential, ReadOnlySpan<char> value)
    {
        Span<byte> key = stackalloc byte[32];
        var bytes = new byte[Encoding.UTF8.GetByteCount(value)];
        try
        {
            if (!Convert.TryFromBase64String(credential.GetValue(), key, out int size) || size != key.Length)
                return RedactedValue;
            Encoding.UTF8.GetBytes(value, bytes);
            return "[hmac:" + Convert.ToHexString(HMACSHA256.HashData(key, bytes)).ToLowerInvariant() + "]";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
#pragma warning restore SUPEREXP001
