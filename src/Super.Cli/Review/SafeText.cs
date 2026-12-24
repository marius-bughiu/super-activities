using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>
/// Text of a workflow for a reader. A workflow can come from somebody else, and a literal can be a secret.
/// Every text of a file passes through here before a renderer writes it.
/// </summary>
internal static class SafeText
{
    private static readonly SecretScanner Scanner = new();
    // Redaction uses the broader patterns, because here a missed value is worse than a hidden one too many.
    private static readonly (SecretFormat Format, Regex Pattern)[] Formats = SecretFormats.All.Select(format =>
        (format, new Regex(format.Broad ?? format.Strict, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))).ToArray();

    // Visual Basic doubles a quote inside a string, and C# escapes it.
    private static readonly Regex[] Strings =
    [
        new(@"""(?:[^""]|"""")*""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)),
        new(@"""(?:[^""\\]|\\[\s\S])*""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
    ];

    /// <summary>The kind of credential in a text, or null.</summary>
    // names: What the text is assigned to.
    internal static string? Secret(string text, bool expression = false, params ReadOnlySpan<string?> names)
    {
        if (text.Length < 4) return null;
        if (text.Length > SecretScanner.MaxText) return "long text";
        try
        {
            if (!expression) return Literal(text, names);
            if (Scanner.Find(text) is [var kind, ..]) return kind;
            foreach (var pattern in Strings)
                foreach (Match match in pattern.Matches(text))
                {
                    // Only a name for the whole value says something about a single literal.
                    var alone = match.Length == text.Trim().Length ? names : [];
                    if (Literal(match.Value[1..^1], alone) is { } found) return found;
                }
            return null;
        }
        catch (RegexMatchTimeoutException) { return "unchecked text"; }
    }

    private static string? Literal(string text, ReadOnlySpan<string?> names)
    {
        if (Scanner.Find(text) is [var kind, ..]) return kind;
        foreach (string? name in names)
            if (name != null && Scanner.Find(text, name) is [var named, ..]) return named;
        foreach (var (format, pattern) in Formats)
            if (format.MayMatch(text) && pattern.IsMatch(text)) return format.Kind;
        return null;
    }

    /// <summary>The text, or a note instead of it if it looks like a secret.</summary>
    internal static string Whole(string text) => Secret(text) is { } secret ? $"(hidden: {secret})" : text;

    /// <summary>The credential that a name or a path means, such as password for DbPassword or Arguments["Password"]. Null for any other.</summary>
    internal static string? Credential(string name)
    {
        try { return Scanner.CredentialName(End(name)); }
        catch (RegexMatchTimeoutException) { return "password"; }
    }

    /// <summary>The part of a name that says whether it means a credential. A name can be a long expression.</summary>
    internal static string End(string name) => name.Length > 200 ? name[^200..] : name;

    // The name of a type is no value, so the name of its property says nothing about it.
    internal static string? Secret(PropertyChange property, XamlValue? value) => value switch
    {
        XamlText { Kind: TextKind.Null } => null,
        XamlText { Kind: TextKind.Type } type => Secret(type.Text),
        XamlText text => Secret(text.Text, text.IsExpression, IsName(property.Name) ? [property.Name] : [property.Name, .. property.Targets]),
        XamlReference reference => Secret(reference.Label),
        _ => null
    };

    // System.Activities names a member or an argument with these, for example as the target of an assignment. A name is no credential.
    private static bool IsName(string path) => path[(path.LastIndexOf('.') + 1)..] is "ArgumentName" or "FieldName" or "MethodName" or "PropertyName";

    /// <summary>
    /// The text on one line with each invisible character as its code. Escape sequences, line breaks and marks
    /// that turn the reading direction around could hide or fake a part of the report.
    /// </summary>
    internal static string Visible(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '\n') result.Append('\u21B5');
            else if (rune.Value == ' ') result.Append(' ');
            else if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned || rune.Value is 0x3164 or 0xFFA0 or 0x115F or 0x1160 or 0x2800)
                result.Append(CultureInfo.InvariantCulture, $"\\u{{{rune.Value:X}}}");
            else result.Append(rune.ToString());
        }
        return result.ToString();
    }

    /// <summary>
    /// Shortens two texts to the place where they first differ. More is set if they also differ behind it. A
    /// harmless edit at the start must not hide a later one.
    /// </summary>
    internal static (string Before, string After, bool More) Excerpt(string before, string after, int limit)
    {
        if (Math.Max(before.Length, after.Length) <= limit) return (before, after, false);
        if (before == after) return (Cut(before, 0, limit), Cut(after, 0, limit), false);
        int same = before.AsSpan().CommonPrefixLength(after), start = Math.Max(0, same - limit / 4), end = 0;
        while (end < Math.Min(before.Length, after.Length) - same && before[^(end + 1)] == after[^(end + 1)]) end++;
        return (Cut(before, start, limit), Cut(after, start, limit), Math.Max(before.Length, after.Length) - end > start + limit);
    }

    internal static string Cut(string text, int start, int limit)
    {
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start])) start--;
        start = Math.Min(start, text.Length);
        int end = Math.Min(text.Length, start + limit);
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        return (start > 0 ? "..." : "") + text[start..end] + (end < text.Length ? "..." : "");
    }

    /// <summary>
    /// A code span. GitHub shows its content as it is, without HTML, links, images, @mentions and #1 references.
    /// The fence is longer than any run of backticks inside, so the text cannot end the span.
    /// </summary>
    internal static string CodeSpan(string text)
    {
        text = Visible(text);
        int longest = 0, run = 0;
        foreach (char c in text) longest = Math.Max(longest, run = c == '`' ? run + 1 : 0);
        string fence = new('`', longest + 1);
        // Markdown removes one space from both ends if both have one.
        string pad = text.Length == 0 || text[0] is '`' or ' ' || text[^1] is '`' or ' ' ? " " : "";
        return fence + pad + text + pad + fence;
    }
}
