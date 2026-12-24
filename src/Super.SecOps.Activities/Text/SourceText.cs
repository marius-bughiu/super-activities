using System.Globalization;
using System.Text;

namespace Super.SecOps.Activities;

/// <summary>
/// A text without invisible characters and with its defanging undone. Every character knows its place in the
/// source. The work grows in proportion to the length of the text, whatever it contains.
/// </summary>
internal sealed class SourceText
{
    // The scanner needs about 17 bytes per character while it runs. A defanged form such as [dot] counts as one character.
    internal const int MaxLength = 4_000_000;
    internal const int MaxSource = 2 * MaxLength;
    // Defang writes [.] for a dot, so it adds at most two to each character that counts. Refang has to read its output.
    internal const int MaxDefanged = MaxSource + 2 * MaxLength;
    private const int MaxLabel = 63;

    [Flags]
    private enum Marks : byte { Weak = 1, Strong = 2, Taken = 4, Inner = 8 }

    private readonly char[] _chars;
    private readonly int[] _starts;
    private readonly int[] _ends;
    private readonly Marks[] _marks;
    private int _uncounted; // Characters of defanged forms after the first one.

    internal SourceText(string source, int maxSource = MaxSource)
    {
        Source = source;
        if (source.Length > maxSource)
            throw TooLong();
        var (clean, origin) = Clean(source);
        int size = Math.Min(clean.Length, MaxLength);
        (_chars, _starts, _ends, _marks) = (new char[size], new int[size], new int[size], new Marks[size]);
        Refang(clean, origin);
        // Invisible characters count too, because Defang writes them again.
        if (source.Length - _uncounted > MaxLength)
            throw TooLong();
    }

    private ArgumentException TooLong() => new($"The text has {Source.Length} characters. The limit is {MaxLength}. Split it first.");

    internal string Source { get; }
    internal int Length { get; private set; }

    /// <summary>A character of the readable text, or NUL outside of it.</summary>
    internal char this[int index] => (uint)index < (uint)Length ? _chars[index] : '\0';

    internal string Slice(int start, int end) => new(_chars, start, end - start);

    /// <summary>
    /// A path, a query or a user name the way a browser sends it. Only in a host are full-width and styled letters
    /// the plain ones. Soft hyphens, zero-width spaces and fixed hyphens come from the layout of a page, so they
    /// are read as in a host. A joiner between two foreign letters belongs to the word, for example in Persian.
    /// </summary>
    internal string Written(int start, int end)
    {
        var text = new StringBuilder(end - start);
        for (int i = start; i < end; i++)
        {
            var raw = Raw(i);
            bool foreign = raw.Length != 0 && raw[0] >= '\u0080';
            if (foreign && i > start && Source[_ends[i - 1] - 1] >= '\u0080')
                foreach (char hidden in Source.AsSpan(_ends[i - 1], Math.Max(0, _starts[i] - _ends[i - 1])))
                    if (hidden is '\u200C' or '\u200D')
                        text.Append(hidden);
            if (foreign && !IsDefanged(i) && raw[0] is not ('\u2010' or '\u2011'))
                text.Append(raw);
            else
                text.Append(_chars[i]);
        }
        return text.ToString();
    }

    internal int Offset(int start) => _starts[start];
    internal string Original(int start, int end) => Source[_starts[start].._ends[end - 1]];
    internal bool IsTaken(int index) => (_marks[index] & Marks.Taken) != 0;
    internal bool IsDefanged(int index) => (_marks[index] & (Marks.Weak | Marks.Strong)) != 0;

    /// <summary>Marks a character that keeps a URL inside another URL clickable.</summary>
    internal void MarkInner(int index) => _marks[index] |= Marks.Inner;
    internal bool IsInner(int index) => (_marks[index] & Marks.Inner) != 0;

    /// <summary>
    /// Whether two characters are one letter of a name that the scanner cannot read, such as a rare ideograph.
    /// The text next to it is then only a part of the name.
    /// </summary>
    internal bool IsLetterPair(int index) => char.IsSurrogatePair(this[index], this[index + 1])
        && char.ConvertToUtf32(this[index], this[index + 1]) is var code
        && (Rune.IsLetterOrDigit(new Rune(code)) || code is >= 0x1F150 and <= 0x1F189);

    internal void Take(int start, int end)
    {
        for (int i = start; i < end; i++)
            _marks[i] |= Marks.Taken;
    }

    /// <summary>Whether the range was defanged, and whether brackets or a scheme such as hxxp leave no doubt.</summary>
    internal (bool Any, bool Strong) Defanged(int start, int end)
    {
        Marks all = 0;
        for (int i = start; i < end; i++)
            all |= _marks[i];
        return ((all & (Marks.Weak | Marks.Strong)) != 0, (all & Marks.Strong) != 0);
    }

    /// <summary>Whether invisible characters were left out inside the range.</summary>
    internal bool HasHidden(int start, int end)
    {
        for (int i = _starts[start]; i < _ends[end - 1]; i++)
            if (IsInvisible(Source[i]))
                return true;
        return false;
    }

    /// <summary>Replaces a letter of a defanged scheme, such as the x in hxxp.</summary>
    internal void Correct(int index, char value)
    {
        _chars[index] = value;
        _marks[index] |= Marks.Strong;
    }

    /// <summary>The character as the source has it, including the brackets around it.</summary>
    internal ReadOnlySpan<char> Raw(int index) => Source.AsSpan(_starts[index], _ends[index] - _starts[index]);

    /// <summary>A name can use letters and digits of every script. Emoji and characters outside the basic plane are not supported.</summary>
    internal static bool IsNameCharacter(char c) => c < 128
        ? Ascii.IsLetterOrDigit(c) || c is '-' or '_' or '.'
        : char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    // Zero-width characters, direction marks and soft hyphens. They break a naive search and show nothing on the screen.
    internal static bool IsInvisible(char c) => c is '\u00AD' or '\u034F' or '\u061C' or '\u180E' or '\uFEFF'
        or (>= '\u200B' and <= '\u200F') or (>= '\u202A' and <= '\u202E') or (>= '\u2060' and <= '\u2064') or (>= '\u2066' and <= '\u2069');

    /// <summary>The characters that browsers read in a host: no invisible ones, plain letters and one kind of dot.</summary>
    internal static string Plain(string text) => new(Clean(text).Text);

    private static (char[] Text, int[] Origin) Clean(string source)
    {
        int length = 0;
        foreach (char c in source)
            length += IsInvisible(c) ? 0 : 1;
        var (text, origin) = (new char[length], new int[length]);
        int at = 0;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (IsInvisible(c))
                continue;
            if (Styled(source, i) is var plain and not '\0')
            {
                (text[at], origin[at++]) = (plain, i);
                i += char.IsHighSurrogate(c) ? 1 : 0;
                continue;
            }
            text[at] = c switch
            {
                >= '\uFF01' and <= '\uFF5E' => (char)(c - 0xFEE0), // Full-width form of an ASCII character.
                '\u3002' or '\uFF61' or '\u2024' => '.',             // IDNA treats the first two as a dot.
                '\u2010' or '\u2011' => '-',
                _ => c
            };
            origin[at++] = i;
        }
        Array.Resize(ref text, at);
        return (text, origin);
    }

    /// <summary>
    /// Returns the plain form of a letter or digit in bold, italic, a circle or a similar style, or NUL. Browsers
    /// read them as the plain ones. A circled or raised digit behind a name is a footnote.
    /// </summary>
    private static char Styled(string source, int index)
    {
        char c = source[index];
        if (char.IsSurrogatePair(source, index))
            return char.ConvertToUtf32(source, index) switch
            {
                >= 0x1D400 and <= 0x1D6A3 and var code => Letter((code - 0x1D400) % 52), // Mathematical letters.
                >= 0x1D7CE and <= 0x1D7FF and var code => (char)('0' + (code - 0x1D7CE) % 10),
                >= 0x1F130 and <= 0x1F149 and var code => Letter(code - 0x1F130), // Letters in squares.
                _ => '\0'
            };
        if (c is >= '\u24B6' and <= '\u24E9')
            return Letter(c - '\u24B6');
        if (StyledDigit(c) is not (var digit and not '\0'))
            return '\0';
        int after = index + 1;
        if (string.CompareOrdinal(source, after, "[.]", 0, 3) == 0)
            after += 3;
        else if (after < source.Length && source[after] == '.')
            after++;
        char next = after < source.Length ? source[after] : '\0';
        if (next == '/' && c >= '\u2460')
            return digit; // http://①②⑦.⓪.⓪.①/
        return char.IsLetterOrDigit(next) || char.IsSurrogate(next) || StyledDigit(next) != '\0' || next is >= '\u24B6' and <= '\u24E9' ? digit : '\0';

        static char Letter(int index) => (char)(index < 26 ? 'A' + index : 'a' + index - 26);
    }

    internal static char StyledDigit(char c) => c switch
    {
        '\u00B9' => '1', '\u00B2' => '2', '\u00B3' => '3', '\u2070' or '\u24EA' => '0',
        >= '\u2074' and <= '\u2079' => (char)('4' + c - '\u2074'),
        >= '\u2080' and <= '\u2089' => (char)('0' + c - '\u2080'),
        >= '\u2460' and <= '\u2468' => (char)('1' + c - '\u2460'),
        _ => '\0'
    };

    private void Refang(char[] text, int[] origin)
    {
        char At(int index) => (uint)index < (uint)text.Length ? text[index] : '\0';
        void Emit(char value, int start, int end, Marks marks)
        {
            if (Length == _chars.Length)
                throw TooLong();
            (_chars[Length], _marks[Length]) = (value, marks);
            _uncounted += marks == 0 ? 0 : end - start - 1;
            // A bold letter has two characters in the source and one here.
            bool pair = char.IsHighSurrogate(Source[origin[end - 1]]) && !char.IsSurrogate(text[end - 1]);
            (_starts[Length], _ends[Length++]) = (origin[start], origin[end - 1] + (pair ? 2 : 1));
        }

        int closer = -1; // Position of the ] in evil[.com]. It joins the letter in front of it.
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            char before = Length == 0 ? '\0' : _chars[Length - 1];
            if (i == closer)
            {
                _marks[Length - 1] |= Marks.Strong;
                _ends[Length - 1] = origin[i++] + 1;
                _uncounted++;
            }
            else if (c is '[' or '(' or '{')
            {
                var (value, end) = ReadToken(text, i);
                if (value == Partial)
                {
                    closer = end;
                    Emit('.', i, i + 2, Marks.Strong);
                    i += 2;
                    continue;
                }
                if (value.Length == 0 && c == '[' && At(i + 1) == '.' && IsNameCharacter(before) && IsNameCharacter(At(i + 2)))
                {
                    Emit('.', i, i += 2, Marks.Weak); // evil[.com
                    continue;
                }
                if (value.Length != 0 && before == ' ' && value is "." or "@" && At(end) == ' '
                    && Length > 1 && IsNameCharacter(_chars[Length - 2]) && IsNameCharacter(At(end + 1)))
                {
                    // evil [.] com
                    Length--;
                    end++;
                    before = _chars[Length - 1];
                    Emit(value[0], i - 1, end, Marks.Strong);
                    i = end;
                }
                else if (value.Length == 0 || (!(value == ":" && (before == ':' || At(end) == '['))
                    && (before == '\0' || end == text.Length || char.IsWhiteSpace(before) || char.IsWhiteSpace(At(end)))))
                {
                    // Brackets on their own, except for the two colons that start or end an IPv6 address.
                    Emit(c, i, ++i, 0);
                }
                else
                {
                    Emit(value[0], i, end, Marks.Strong);
                    foreach (char next in value.AsSpan(1))
                    {
                        // The first character stands for the whole token in the source.
                        Emit(next, end - 1, end, Marks.Strong);
                        _starts[Length - 1] = _ends[Length - 1];
                        _uncounted--;
                    }
                    i = end;
                }
            }
            else if (c == '\\' && At(i + 1) == '.' && IsNameCharacter(before) && IsNameCharacter(At(i + 2)))
            {
                Emit('.', i, i += 2, Marks.Weak); // evil\.com
            }
            else if (c == '\\' && At(i + 1) == '/' && (before is ':' or '/' || IsNameCharacter(before)))
            {
                Emit('/', i, i += 2, 0); // http:\/\/ in JSON is an escaped slash and no defanging.
            }
            else if (c == '.' && At(i + 1) == ']' && IsNameCharacter(before) && IsNameCharacter(At(i + 2)))
            {
                Emit('.', i, i += 2, Marks.Weak); // evil.]com
            }
            else
            {
                Emit(c, i, ++i, 0);
            }
        }
    }

    /// <summary>
    /// Reads [.] and similar forms. Returns <see cref="Partial"/> with the position of the closing
    /// bracket for evil[.com], and an empty text for ordinary brackets.
    /// </summary>
    private static (string Value, int End) ReadToken(char[] text, int start)
    {
        char close = text[start] switch { '[' => ']', '(' => ')', _ => '}' };
        int i = start + 1;
        char At(int index) => index < text.Length ? text[index] : '\0';
        if (At(i) == ' ')
            i++;
        bool Has(string word) => i + word.Length <= text.Length
            && text.AsSpan(i, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase);
        foreach (var (written, value) in Tokens)
        {
            if (!Has(written))
                continue;
            int end = i + written.Length;
            if (At(end) == ' ')
                end++;
            if (At(end) == close)
                return (value, end + 1);
        }

        if (At(start + 1) == '.' && start > 0 && IsNameCharacter(text[start - 1]))
        {
            int end = start + 2;
            while (end - start <= MaxLabel + 2 && At(end) is not '.' && IsNameCharacter(At(end)))
                end++;
            if (end > start + 2 && At(end) == close)
                return (Partial, end);
        }
        return ("", start);
    }

    private const string Partial = "[.";
    private static readonly (string Written, string Value)[] Tokens =
    [
        (".", "."), ("dot", "."), ("@", "@"), ("at", "@"), ("://", "://"), (":", ":"), ("//", "//"), ("/", "/")
    ];

    /// <summary>Copies the source with some characters replaced. The callback returns null to keep a character.</summary>
    internal void Rewrite(StringBuilder output, int start, int end, Func<int, string?> replace)
    {
        for (int i = start; i < end; i++)
        {
            if (i > start) // Invisible characters stay where they are.
                output.Append(Source, _ends[i - 1], Math.Max(0, _starts[i] - _ends[i - 1]));
            if (replace(i) is { } text)
                output.Append(text);
            else
                output.Append(Raw(i));
        }
    }
}
