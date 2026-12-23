using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.DataProtection.Activities;

#pragma warning disable SUPEREXP001 // The detectors are an experimental Abstractions contract.
internal static class ValueMask
{
    private const string Hidden = "[redacted]";
    private static readonly RedactionDetectors Email = new(null, ["email"]);

    // Every format hides the whole value when it does not recognize it.
    internal static string Apply(string value, MaskFormat format, string? pattern) => format switch
    {
        MaskFormat.Card => new RedactionMatch("card", 0, value.Trim().Length).Mask(value.Trim()),
        MaskFormat.Email => MaskEmail(value.Trim()),
        MaskFormat.Phone => MaskPhone(value.Trim()),
        MaskFormat.Custom => MaskCustom(value, pattern),
        _ => throw new ArgumentException("Select Card, Email, Phone or Custom.", nameof(format))
    };

    private static string MaskEmail(string value)
    {
        if (Email.Find(value) is not [{ Detector: "email", Index: 0 } match] || match.Length != value.Length) return Hidden;
        int at = value.IndexOf('@');
        // One character of a very short name would give most of it away.
        return (at > 2 ? value[..1] : "") + "***" + value[at..];
    }

    private static string MaskPhone(string value)
    {
        int digits = value.Count(Digit);
        // E.164 allows 15 digits. With fewer than eight, the last four would be most of the number.
        if (digits is < 8 or > 15 || value.Where((c, i) => !Digit(c) &&
            c is not (' ' or '\u00A0' or '\u202F' or '-' or '.' or '(' or ')' or '/') && (c != '+' || i != 0)).Any()) return Hidden;
        return string.Concat(value.Select(c => Digit(c) && digits-- > 4 ? '*' : c));
    }

    private static bool Digit(char c) => c is >= '0' and <= '9';

    private static string MaskCustom(string value, string? pattern)
    {
        if (string.IsNullOrEmpty(pattern) || pattern.Length > 512) throw InvalidPattern();
        Match match;
        try { match = Regex.Match(value, $@"\A(?:{pattern})\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
        catch (RegexMatchTimeoutException) { return Hidden; } // The exception contains the value.
        catch (ArgumentException) { throw InvalidPattern(); }
        if (!match.Success) return Hidden;

        var result = new string('*', value.Length).ToCharArray();
        foreach (var kept in match.Groups.Values.Skip(1).SelectMany(static group => group.Captures))
            for (int i = kept.Index; i < kept.Index + kept.Length; i++)
                // A pattern can split a surrogate pair. Half of one is not valid text.
                if (!char.IsSurrogate(value[i])) result[i] = value[i];
        // A pattern that keeps everything masks nothing. The value itself can contain an asterisk.
        string masked = new(result);
        return masked == value ? Hidden : masked;
    }

    private static ArgumentException InvalidPattern() =>
        new("Enter a valid regular expression of at most 512 characters.", nameof(MaskValue.Pattern));
}
#pragma warning restore SUPEREXP001
