using System.Text;

namespace Super.Cli.Xaml;

/// <summary>Markup in an attribute, such as {x:Type ui:Order}.</summary>
/// <param name="Type">The name of the type as in the file, with its prefix and type arguments.</param>
/// <param name="Arguments">In the order of the file. One without a name is for the constructor. A value is a text or markup.</param>
/// <param name="Values">The number of texts and types in the whole markup.</param>
internal sealed record MarkupExtension(string Type, IReadOnlyList<(string? Name, object Value)> Arguments, int Values)
{
    private const int MaxNesting = 32;
    private static readonly char[] White = [' ', '\t', '\n', '\r', '\f'];

    /// <summary>Reads the whole text of an attribute. Returns null if a reader of XAML does not accept it.</summary>
    /// <param name="max">The largest number of values.</param>
    /// <exception cref="InvalidDataException">The markup has more values.</exception>
    internal static MarkupExtension? Parse(string text, int max) => Parse(text, max, 0);

    private static MarkupExtension? Parse(string text, int max, int depth)
    {
        int position = 0, values = 0;
        var result = Extension(depth);
        return position == text.Length ? result : null;

        // The position is at the opening brace. Afterwards it is behind the closing one.
        MarkupExtension? Extension(int depth)
        {
            if (depth == MaxNesting) return null;
            int before = Count(1);
            position++;
            Space();
            int start = position;
            while (position < text.Length && text[position] is not (' ' or ',' or '=' or '{' or '}' or '\'' or '"' or '\\')) position++;
            string type = text[start..position];
            // Only a space separates the arguments.
            if (type.Length == 0 || position == text.Length || text[position] is not (' ' or '}')) return null;
            var arguments = new List<(string?, object)>();
            for (Space(); position < text.Length; Space())
            {
                if (text[position] == '}')
                {
                    position++;
                    return new(type, arguments, values - before);
                }
                if (arguments.Count > 0)
                {
                    if (text[position++] != ',') return null;
                    Space();
                }
                if (Value(depth, out string? name) is not { } value) return null;
                Space();
                if (name != null && position < text.Length && text[position] == '=')
                {
                    position++;
                    Space();
                    if (Value(depth, out _) is not { } named) return null;
                    arguments.Add((name, named));
                }
                // The constructor comes first.
                else if (arguments is [.., (not null, _)]) return null;
                else arguments.Add((null, value));
            }
            return null;
        }

        // plain: The text as it is, which can be the name of an argument.
        object? Value(int depth, out string? plain)
        {
            plain = null;
            if (position == text.Length) return null;
            char quote = text[position];
            if (quote == '{' && !Escapes(text, position)) return Extension(depth + 1);
            Count(1);
            var result = new StringBuilder();
            if (quote is '\'' or '"')
            {
                for (position++; position < text.Length && text[position] != quote; position++)
                {
                    if (text[position] == '\\') result.Append(text[position++]);
                    if (position < text.Length) result.Append(text[position]);
                }
                if (position++ >= text.Length) return null;
                string quoted = result.ToString();
                if (!quoted.StartsWith('{') || Escapes(quoted, 0)) return Unescape(quoted);
                if (Parse(Unescape(quoted), max - values, depth + 1) is not { } inner) return null;
                Count(inner.Values);
                return inner;
            }
            // A text can have pairs of braces.
            int braces = 0;
            for (; position < text.Length; position++)
            {
                char next = text[position];
                if (next == '\\')
                {
                    result.Append(next);
                    if (++position < text.Length) result.Append(text[position]);
                    continue;
                }
                if (next is ',' or '=' || next == '}' && braces == 0) break;
                if (next is '\'' or '"' && result.Length > 0) return null;
                braces += next == '{' ? 1 : next == '}' ? -1 : 0;
                result.Append(next);
            }
            plain = result.ToString().Trim(White);
            return braces > 0 || result.Length == 0 ? null : Unescape(plain);
        }

        int Count(int more)
        {
            if (values > max - more) throw new InvalidDataException("The markup extensions of all attributes together have more than 100,000 values.");
            return (values += more) - more;
        }

        void Space()
        {
            while (position < text.Length && White.Contains(text[position])) position++;
        }
    }

    private static bool Escapes(string text, int position) => position + 1 < text.Length && text[position + 1] == '}';

    private static string Unescape(string text)
    {
        if (text.StartsWith("{}", StringComparison.Ordinal)) text = text[2..];
        if (!text.Contains('\\')) return text;
        var result = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
            if (text[i] != '\\') result.Append(text[i]);
            else if (++i < text.Length) result.Append(text[i]);
        return result.ToString();
    }
}
