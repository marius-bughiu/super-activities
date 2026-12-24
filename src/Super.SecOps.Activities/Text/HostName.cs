using System.Globalization;
using System.Text.RegularExpressions;

namespace Super.SecOps.Activities;

/// <summary>Checks names and converts them to lower case and Punycode.</summary>
internal static class HostName
{
    private static readonly IdnMapping Idn = new() { UseStd3AsciiRules = true };

    // Names from RFC 2606, RFC 6761, RFC 6762 and the internal domain that ICANN reserved in 2024.
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
        { "example", "internal", "invalid", "local", "localhost", "test" };

    // RFC 5892 allows letters, digits and marks, but no emoji, parts of Korean letters or repeat signs. RFC 5893 keeps
    // Hebrew, Arabic and the scripts next to them apart from those that are written from left to right. Characters with
    // rules of their own, such as a middle dot, do not match. Python's idna package accepts every name that matches.
    private static readonly Regex International = new(
        @"\A(?!.*(?:-\p{M}|[\u0640\u07FA\u1100-\u11FF\u20D0-\u20FF\u302E-\u303B\uA960-\uA97F\uD7B0-\uD7FF\uFE73]))(?:[\p{L}0-9-[\u0590-\u08FF]][\p{L}\p{Mn}\p{Mc}0-9\--[\u0590-\u08FF]]*" +
        @"|[\p{L}-[^\u0590-\u08FF]](?:[\p{L}\p{Mn}\p{Mc}-[^\u0590-\u08FF]]|[0-9-])*)\z", RegexOptions.CultureInvariant);

    /// <summary>Returns the ASCII form of a name, or null when no DNS name can look like that.</summary>
    internal static string? ToAscii(string name) => Normalize(name, out _);

    internal static string? Normalize(string name, out IndicatorHints hints)
    {
        hints = IndicatorHints.None;
        if (name.EndsWith('.'))
            name = name[..^1];
        if (name.Length is 0 or > 253)
            return null;
        string[] labels = name.Split('.');
        for (int i = 0; i < labels.Length; i++)
        {
            string label = labels[i].ToLowerInvariant();
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
                return null;
            if (label.All(static c => c < 128))
            {
                if (!label.All(static c => Ascii.IsLetterOrDigit(c) || c is '-' or '_'))
                    return null;
                if (label.StartsWith("xn--", StringComparison.Ordinal))
                    hints |= IndicatorHints.InternationalName | (MixesScripts(ToUnicode(label)) ? IndicatorHints.MixedScripts : 0);
            }
            else
            {
                hints |= IndicatorHints.InternationalName | (MixesScripts(label) ? IndicatorHints.MixedScripts : 0);
                try { label = Idn.GetAscii(label); }
                catch (ArgumentException) { return null; }
                // Some characters stand for several, such as a digit with a dot.
                if (label.Contains('.') || label.Length > 63)
                    return null;
            }
            labels[i] = label;
        }
        name = string.Join('.', labels);
        if (Reserved.Contains(labels[^1]) || labels.Length == 1)
            hints |= IndicatorHints.NonPublicHost;
        return name.Length > 253 ? null : name;
    }

    internal static bool IsReserved(string asciiName) => Reserved.Contains(asciiName[(asciiName.LastIndexOf('.') + 1)..]);

    /// <summary>
    /// Whether every label follows RFC 5890. The DNS has other names too, such as _dmarc.example.com and names with emoji.
    /// </summary>
    internal static bool FollowsRfc5890(string asciiName) => asciiName.Split('.').All(static label => !label.Contains('_')
        && (label.Length < 4 || label[2] != '-' || label[3] != '-' || IsInternational(label)));

    // Punycode in its only valid form comes back from the name that it stands for.
    private static bool IsInternational(string label)
    {
        string name = ToUnicode(label);
        try { return name != label && International.IsMatch(name) && Idn.GetAscii(name) == label; }
        catch (ArgumentException) { return false; }
    }

    private static string ToUnicode(string label)
    {
        try { return Idn.GetUnicode(label); }
        catch (ArgumentException) { return label; }
    }

    /// <summary>
    /// Whether one label combines Latin with a script that has nearly identical letters. Japanese and other
    /// languages that combine scripts legitimately are not reported.
    /// </summary>
    private static bool MixesScripts(string label)
    {
        int scripts = 0;
        foreach (char c in label)
            scripts |= c switch
            {
                >= 'a' and <= 'z' or >= '\u00C0' and <= '\u024F' => 1, // Latin
                >= '\u0370' and <= '\u03FF' => 2,                      // Greek
                >= '\u0400' and <= '\u052F' => 4,                      // Cyrillic
                >= '\u0530' and <= '\u058F' => 8,                      // Armenian
                >= '\u13A0' and <= '\u13FF' or >= '\uAB70' and <= '\uABBF' => 16, // Cherokee
                _ => 0
            };
        return (scripts & (scripts - 1)) != 0;
    }
}
