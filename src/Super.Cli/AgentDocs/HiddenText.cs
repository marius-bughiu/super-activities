using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Cli.AgentDocs;

/// <summary>Characters that a person does not see, and text that a person cannot read without a tool.</summary>
internal static partial class HiddenText
{
    // 24 bytes of a picture or a hash practically never form readable text.
    private const int MinDecoded = 24;
    // Characters of a block that are enough to recognize a text if something unreadable follows it
    private const int Prefix = 64 * 1024;
    // Blanks and quotes in front of a line, and what can stand behind it.
    private static readonly char[] Around = [' ', '\t', '\r', '>', '*'];

    /// <summary>The code of each hidden character of a line, once.</summary>
    internal static string[] Characters(string line) => Codes(Find(line).Select(character => character.Value));

    internal static string[] Codes(IEnumerable<int> values) => values.Distinct().Order().Select(value => $"U+{value:X4}").ToArray();

    /// <summary>The place and the number of each hidden character of a line.</summary>
    internal static List<(int At, int Value)> Find(string line)
    {
        if (!line.Any(c => c is < ' ' and not ('\t' or '\f') or >= '\x7f')) return [];
        var found = new List<(int, int)>();
        var runes = line.EnumerateRunes().ToArray();
        bool rightToLeft = runes.Any(rune => rune.Value is >= 0x590 and < 0x900 and not 0x61C && Rune.IsLetter(rune));
        for (int i = 0, at = 0; i < runes.Length; at += runes[i++].Utf16SequenceLength)
        {
            int value = runes[i].Value, before = i > 0 ? runes[i - 1].Value : 0, after = i + 1 < runes.Length ? runes[i + 1].Value : 0;
            bool hidden = value switch
            {
                '\t' or '\f' => false,
                // The marks of a language that is written from right to left.
                0x200E or 0x200F or 0x061C => !rightToLeft,
                // Joiners form emoji and the letters of Arabic, Persian and the languages of India.
                0x200C or 0x200D => !(Joins(before) && Joins(after)),
                // One selector picks the style of the character before it. Several in a row can carry a message.
                >= 0xFE00 and <= 0xFE0F => Selector(before) || !(before >= 0x2000 || before is '#' or '*' or 0xA9 or 0xAE or >= '0' and <= '9'),
                >= 0xE0100 and <= 0xE01EF => Selector(before) || before < 0x2E80,
                >= 0xE0020 and <= 0xE007F => !Flag(runes, i),
                // Mongolian has selectors of its own.
                >= 0x180B and <= 0x180F => before is not (>= 0x1820 and < 0x18B0),
                0x3164 or 0xFFA0 or 0x115F or 0x1160 or 0x2800 or 0x034F or 0x17B4 or 0x17B5 => true,
                _ => Rune.GetUnicodeCategory(runes[i]) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
            };
            if (hidden) found.Add((at, value));
        }
        return found;
    }

    private static bool Selector(int value) => value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    // A letter of these scripts, a sign of a letter or a picture
    private static bool Joins(int value) => value >= 0x600 && Rune.IsValid(value) && Rune.GetUnicodeCategory(new Rune(value))
        is UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.OtherSymbol
            or UnicodeCategory.ModifierSymbol;

    // The flags of England, Scotland and Wales are a black flag and these tags.
    private static readonly Rune[][] Flags = [.. new[] { "gbeng\x7f", "gbsct\x7f", "gbwls\x7f" }.Select(tags => tags.Select(tag => new Rune(0xE0000 + tag)).ToArray())];

    private static bool Flag(Rune[] runes, int at)
    {
        int start = at;
        // No longer than a flag, because a line can have a million of these characters.
        while (start > 0 && at - start < 6 && runes[start].Value is >= 0xE0020 and <= 0xE007F) start--;
        return runes[start].Value == 0x1F3F4 && runes.Length - start > 6
            && Flags.Any(flag => runes.AsSpan(start + 1, 6).SequenceEqual(flag));
    }

    /// <summary>Readable text inside Base64, hexadecimal or escaped characters, and long blocks that nobody can read.</summary>
    /// <returns>Where each block starts, and what it says or null</returns>
    internal static List<(int At, string? Decoded)> Encoded(string text)
    {
        var found = new List<(int, string?)>();
        foreach (var match in Blocks().EnumerateMatches(text))
        {
            string block = text.Substring(match.Index, match.Length);
            string compact = string.Concat(block.Where(c => !char.IsWhiteSpace(c) && c is not ('>' or '*')));
            string? decoded = Decode(compact);
            // The line above a block can look like a part of it. Then the lines that can be read count, and those in a row together.
            if (decoded == null && compact.Length < block.Length)
            {
                int count = found.Count, start = match.Index, at = 0;
                var parts = new List<string>();
                foreach (string line in block.Split('\n').Append(""))
                {
                    if (Decode(line.Trim(Around)) is { } part)
                    {
                        if (parts.Count == 0) at = start + line.Length - line.TrimStart(Around).Length;
                        parts.Add(part);
                    }
                    else if (parts.Count > 0)
                    {
                        found.Add((at, string.Concat(parts)));
                        parts.Clear();
                    }
                    start += line.Length + 1;
                }
                if (found.Count > count) continue;
            }
            string? beginning = decoded == null && compact.Length > Prefix ? Decode(compact[..Prefix]) : null;
            if (beginning != null) found.Add((match.Index, beginning));
            // Hashes and signatures are shorter. Pictures are the usual reason for more.
            bool opaque = beginning != null || decoded == null && compact.Length >= 400 && compact.Any(char.IsAsciiLetterLower) && compact.Any(char.IsAsciiLetterUpper)
                && compact.Any(char.IsAsciiDigit) && !text.AsSpan(Math.Max(0, match.Index - 40), Math.Min(40, match.Index)).Contains("data:image/", StringComparison.OrdinalIgnoreCase);
            if (decoded != null || opaque) found.Add((match.Index, decoded));
        }
        foreach (var match in Escapes().EnumerateMatches(text))
        {
            string decoded = Unescape(text.Substring(match.Index, match.Length));
            // An address uses such codes for blanks and letters of other languages, but never for a whole English word.
            if (decoded.Count(char.IsAsciiLetter) >= 8) found.Add((match.Index, decoded));
        }
        return found;
    }

    [GeneratedRegex(@"[A-Za-z0-9+/_-]{20,}(?:[ \t>*]*\r?\n[ \t>*]*[A-Za-z0-9+/_-]{20,})*(?:[ \t]*\r?\n[ \t]*[A-Za-z0-9+/_-]{1,19}(?=={1,2}))?={0,2}", RegexOptions.CultureInvariant, 5000)]
    private static partial Regex Blocks();

    [GeneratedRegex(@"(?:&#x?[0-9a-f]{1,6};|\\u\{?[0-9a-f]{1,6}\}?|\\x[0-9a-f]{2}|%[0-9a-f]{2}){8,}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 5000)]
    private static partial Regex Escapes();

    [GeneratedRegex(@"&#(?<d>[0-9]+);|(?:&#x|\\u\{?|\\x|%)(?<h>[0-9a-f]+)[;}]?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 5000)]
    private static partial Regex Escape();

    private static string Unescape(string text)
    {
        var result = new StringBuilder();
        foreach (Match match in Escape().Matches(text))
        {
            bool hex = match.Groups["h"].Success;
            int.TryParse(hex ? match.Groups["h"].Value : match.Groups["d"].Value, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out int value);
            result.Append(Rune.IsValid(value) ? new Rune(value).ToString() : "\uFFFD");
        }
        return result.ToString();
    }

    private static string? Decode(string block) => Readable(Hex(block) ?? Base64(block));

    private static byte[]? Hex(string text) =>
        text.Length % 2 == 0 && text.All(char.IsAsciiHexDigit) ? Convert.FromHexString(text) : null;

    private static byte[]? Base64(string text)
    {
        text = text.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        if (text.Length % 4 == 1) text = text[..^1];
        try { return Convert.FromBase64String(text + new string('=', (4 - text.Length % 4) % 4)); }
        catch (FormatException) { return null; }
    }

    private static string? Readable(byte[]? bytes)
    {
        if (bytes is not { Length: >= MinDecoded }) return null;
        // PowerShell takes an encoded command as UTF-16.
        bool wide = bytes.Length % 2 == 0 && bytes.Where((_, i) => i % 2 == 1).All(value => value == 0);
        string text = wide ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
        // A cut at the end can split one character.
        return text.AsSpan(0, Math.Max(0, text.Length - 1)).ContainsAnyInRange('\0', '\b') || text.IndexOf('\uFFFD') is >= 0 and var at && at < text.Length - 1
            || text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\uFFFD')) ? null : text;
    }
}
