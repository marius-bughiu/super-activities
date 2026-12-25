using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.Cli.Access;

/// <summary>Names from an export for a report. An export is untrusted, even if Super wrote the events.</summary>
internal sealed partial class SafeText(int cache = 100_000)
{
    internal const string Withheld = "[withheld]";
    // The longest folder path that Orchestrator can have is shorter. The schema of the inventory allows 1024 characters.
    internal const int MaxLength = 1000;

#pragma warning disable SUPEREXP001
    // The redaction of the Robot, without the detectors for personal data. The name of an account can be an email address.
    // It allows more time than on a Robot, so that a busy computer does not change the report.
    private static readonly RedactionDetectors Secrets = new(null,
        RedactionDetectors.Names.Except(["email", "card", "iban"]), TimeSpan.FromSeconds(2));
#pragma warning restore SUPEREXP001

    // The same few names occur in every event. The check for secrets is much slower than this lookup.
    private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);

    /// <summary>
    /// Printable text, or a fixed marker for one that contains a secret. Only for what people read. Two different names
    /// can give the same text, so compare the names themselves.
    /// </summary>
    internal string Clean(string text)
    {
        if (_known.TryGetValue(text, out string? known)) return known;
        if (_known.Count >= cache) _known.Clear();
        return _known[text] = Secrets.Find(text).Count != 0 ? Withheld : Printable.Clean(text, MaxLength);
    }

    /// <summary>Whether a report must leave this name out.</summary>
    internal bool IsSecret(string text) => Clean(text) == Withheld;

    /// <summary>
    /// Whether Super hid a part of this name before it wrote the event. Such a name stands for one that nobody can tell
    /// from here, so it must never count as the name of another thing.
    /// </summary>
    internal static bool IsHidden(string text) => Marker().IsMatch(text);

    // The markers of this report, ValueRedaction, RunConfiguration.Scrub and RedactionMatch.Mask, which keeps ten digits of a card number.
    [GeneratedRegex(@"\[(?:withheld|redacted|hmac|truncated|unformattable)\b|(?<![0-9])[0-9]{6}\*{2,9}[0-9]{4}(?![0-9])|\AConfiguration details withheld\.\z", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
}
