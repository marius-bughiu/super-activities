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

    /// <summary>The kind of credential in a text, or null.</summary>
    // kind: Whether the text is code, and in which language.
    // names: What the text is assigned to.
    internal static string? Secret(string text, TextKind kind = TextKind.Literal, params ReadOnlySpan<string?> names)
    {
        if (text.Length < 4) return null;
        if (text.Length > SecretScanner.MaxText) return "long text";
        try
        {
            if (kind is not (TextKind.VisualBasic or TextKind.CSharp)) return Literal(text, names);
            return Scanner.Find(text) is [var found, ..] ? found : Code(text, kind == TextKind.CSharp, names);
        }
        catch (RegexMatchTimeoutException) { return "unchecked text"; }
    }

    // One part of an expression can be the credential, as in "..." & suffix, so the names count for each text in it. The text
    // in Config("DbPassword") is the name of a password and none itself.
    private static string? Code(string source, bool csharp, ReadOnlySpan<string?> names)
    {
        var code = Expression.Whole(source, csharp, int.MaxValue);
        if (!code.IsComplete) return "unchecked text";
        foreach (string text in code.Tokens.Where(token => token.Kind == TokenKind.Text).Select(token => token.Value).Concat(code.Comments))
            if (Literal(text, names) is { } found) return found;
        // "password=" & "..." is one text, and the code can say what a text is, as in Connect(password:="...").
        var values = new CodeValues(code);
        foreach (var literal in values.Literals)
        {
            foreach (string part in literal.Text.Split(SecretScanner.Hole))
                if (Literal(part, [literal.Name]) is { } found) return found;
            if (Parts(literal.Text.Replace($"{SecretScanner.Hole}", ""), [literal.Name, .. names]) is { } joined) return joined;
        }
        // Each text in a call can be the one that it returns, or a part of it, as in "Basic " & Encode("..." & "...").
        foreach (var (places, credential) in values.Credentials)
        {
            string name = Scanner.IsCredentialName(credential) ? credential : "password";
            foreach (int place in places)
                if (Literal(code.At(place).Value, [name]) is { } found) return found;
            if (Parts(string.Concat(places.Select(place => code.At(place).Value)), [name]) is { } joined) return joined;
        }
        return Parts(Texts(source, csharp), names);
    }

    // The texts in an expression. Most numbers are a place or a length, as in text.Substring(4, 16).
    private static string Texts(string source, bool csharp) =>
        string.Concat(TokenReader.Read(source, csharp).Where(token => token.Kind == TokenKind.Text && !token.IsNumber).Select(token => token.Value));

    // Each part of a credential can be too short to look like one, as in "..." & "..." or String.Concat("...", "..."). Only a
    // name says that they belong together.
    private static string? Parts(string text, ReadOnlySpan<string?> names)
    {
        foreach (string? name in names)
            if (Scanner.IsCredentialName(name) && Scanner.Find(text, name) is [var kind, ..]) return kind;
        return null;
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

    /// <summary>The credential that an expression names, such as the target of an assignment. C# can write a letter as its code, as in p\u0061ssword.</summary>
    internal static string? Credential(XamlText text) => Credential(text.Text)
        ?? (text.IsExpression ? Credential(string.Concat(TokenReader.Read(text.Text, text.Kind == TextKind.CSharp).Where(token => token.Kind != TokenKind.Comment).Select(token => token.Value))) : null);

    /// <summary>The part of a name that says whether it means a credential. A name can be a long expression, but only its letters and digits count.</summary>
    internal static string End(string name) => name.Length > 200 ? string.Concat(name.Where(char.IsLetterOrDigit).TakeLast(200)) : name;

    /// <summary>The credential in the joined texts of values with a target, such as the characters of an array for a password. Null for any others.</summary>
    internal static string? Joined(IEnumerable<PropertyChange> properties)
    {
        var assigned = properties.Where(property => property.Targets.Count > 0).ToArray();
        return Secret(string.Concat(assigned.Select(property => Part(property, property.Before) + Part(property, property.After))), names: [.. assigned.SelectMany(property => property.Targets).Distinct()]);
    }

    // The text that a value adds to a credential.
    private static string Part(PropertyChange property, XamlValue? value) => value switch
    {
        _ when LastName(property) is "To" or "Result" || IsName(property) => "",
        XamlText { IsExpression: true } code => Texts(code.Text, code.Kind == TextKind.CSharp),
        XamlText { Kind: TextKind.Literal } text => text.Text,
        _ => ""
    };

    internal static string? Secret(PropertyChange property, XamlValue? value) =>
        Alone(property, value) ?? (property.PartOf != null && Part(property, value).Length > 0 ? property.PartOf : null);

    private static string? Alone(PropertyChange property, XamlValue? value) => value switch
    {
        XamlText { Kind: TextKind.Null } => null,
        // The name of a type is no value, so the name of its property says nothing about it.
        XamlText { Kind: TextKind.Type } type => Secret(type.Text),
        // As a plain text, "password = Find();" would look like a part of a connection string.
        XamlText { Kind: TextKind.Literal } source when property.Languages.Count > 0 =>
            property.Languages.Select(language => Secret(source.Text, language, Names(property))).FirstOrDefault(found => found != null),
        XamlText text => Secret(text.Text, text.Kind, Names(property)),
        XamlReference reference => Secret(reference.Label),
        _ => null
    };

    private static string?[] Names(PropertyChange property) => IsName(property) ? [property.Name] : [property.Name, .. property.Targets];

    // System.Activities names a member or an argument with these, for example as the target of an assignment. A name is no credential.
    private static bool IsName(PropertyChange property) => LastName(property) is "ArgumentName" or "FieldName" or "MethodName" or "PropertyName";

    private static string LastName(PropertyChange property) => property.Name[(property.Name.LastIndexOf('.') + 1)..];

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
            else if (IsInvisible(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator)
                result.Append(CultureInfo.InvariantCulture, $"\\u{{{rune.Value:X}}}");
            else result.Append(rune.ToString());
        }
        return result.ToString();
    }

    /// <summary>Whether a character has no picture of its own. A selector changes the one before it, and several in a row can carry a message.</summary>
    internal static bool IsInvisible(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
        || rune.Value is 0x3164 or 0xFFA0 or 0x115F or 0x1160 or 0x2800 or 0x034F or 0x17B4 or 0x17B5 or >= 0x180B and <= 0x180F
            or >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    /// <summary>
    /// The visible text for the log of a pipeline. Azure Pipelines and GitHub run a command that starts with ## anywhere in a
    /// line, and GitHub also one that starts with :: after spaces.
    /// </summary>
    internal static string Log(string text) => Visible(text).Replace("##", @"#\u{23}").Replace("::", @":\u{3A}");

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
