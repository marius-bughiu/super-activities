using System.Globalization;
using System.Text.RegularExpressions;

namespace Super.Json.Activities;

internal static partial class JmesPathEngine
{
    // Parentheses, filters, projections and arguments call the parser and the evaluation again.
    internal const int MaxNesting = 128;

    private enum Kind
    {
        End, Name, QuotedName, Literal, Number, Current, Reference, Comma, Colon, CloseParenthesis, CloseBracket, CloseBrace,
        Pipe, Or, And, Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual, Flatten, Star, Filter, Dot, Not,
        OpenBrace, OpenBracket, OpenParenthesis
    }

    private readonly record struct Token(Kind Kind, int Position, string Text, object? Value = null);

    private static List<Token> Scan(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var start = i;
            var c = text[i++];
            bool Next(char expected)
            {
                if (i == text.Length || text[i] != expected) return false;
                i++;
                return true;
            }

            if (c is ' ' or '\t' or '\n' or '\r') continue;
            object? value = null;
            Kind kind;
            if (IsLetter(c))
            {
                while (i < text.Length && (IsLetter(text[i]) || IsDigit(text[i]))) i++;
                kind = Kind.Name;
            }
            else if (IsDigit(c) || (c == '-' && i < text.Length && IsDigit(text[i])))
            {
                while (i < text.Length && IsDigit(text[i])) i++;
                kind = Kind.Number;
            }
            else if (c is '"' or '\'' or '`')
            {
                i = FindEnd(text, start);
                kind = c == '"' ? Kind.QuotedName : Kind.Literal;
                value = Unquote(text[start..i], start);
            }
            else
            {
                kind = c switch
                {
                    '.' => Kind.Dot,
                    '*' => Kind.Star,
                    '@' => Kind.Current,
                    ',' => Kind.Comma,
                    ':' => Kind.Colon,
                    '(' => Kind.OpenParenthesis,
                    ')' => Kind.CloseParenthesis,
                    '{' => Kind.OpenBrace,
                    '}' => Kind.CloseBrace,
                    ']' => Kind.CloseBracket,
                    '[' => Next(']') ? Kind.Flatten : Next('?') ? Kind.Filter : Kind.OpenBracket,
                    '|' => Next('|') ? Kind.Or : Kind.Pipe,
                    '&' => Next('&') ? Kind.And : Kind.Reference,
                    '!' => Next('=') ? Kind.NotEqual : Kind.Not,
                    '<' => Next('=') ? Kind.LessOrEqual : Kind.Less,
                    '>' => Next('=') ? Kind.GreaterOrEqual : Kind.Greater,
                    '=' when Next('=') => Kind.Equal,
                    _ => throw Unexpected(c.ToString(), start)
                };
            }
            tokens.Add(new(kind, start, text[start..i], value));
        }
        tokens.Add(new(Kind.End, text.Length, ""));
        return tokens;
    }

    private static bool IsLetter(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_';
    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    // A backslash hides the next character.
    private static int FindEnd(string text, int start)
    {
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\') i++;
            else if (text[i] == text[start]) return i + 1;
        }
        throw new FormatException($"The {text[start]} at position {start + 1} has no closing {text[start]}.");
    }

    // "name" is a JSON string, `100` any JSON and 'text' plain text.
    private static object? Unquote(string quoted, int start)
    {
        var quote = quoted[0];
        try
        {
            if (quote == '"') return (string?)JsonInput.Parse(quoted);
        }
        catch (FormatException) { throw new FormatException($"The name in double quotes at position {start + 1} is not a valid JSON string."); }

        // Only the closing character needs a backslash. Every other backslash is part of the text.
        var text = Regex.Replace(quoted[1..^1], @"\\(.)", match => match.Groups[1].Value == quote.ToString() ? quote.ToString() : match.Value,
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (quote == '\'') return new Newtonsoft.Json.Linq.JValue(text);
        try { return Plain(JsonInput.Parse(text)); }
        catch (FormatException error) { throw new FormatException($"The text in backticks {error.Message} Write plain text in single quotes."); }
    }

    private static FormatException Unexpected(string text, int position) => new(text.Length == 0 ? "The expression ends too early."
        : $"{(text.Length > 20 ? text[..20] + "..." : text)} is not expected at position {position + 1}.");

    // The stronger operator takes the operand between two of them. Up to Flatten, an operator also ends a projection.
    // As in the reference implementation, a[?x].b[?y] applies the second filter to the list of b, but a[*].b[?y] to each b.
    private static int Strength(Kind kind) => kind switch
    {
        Kind.Pipe => 1,
        Kind.Or => 2,
        Kind.And => 3,
        Kind.Equal or Kind.NotEqual or Kind.Less or Kind.LessOrEqual or Kind.Greater or Kind.GreaterOrEqual => 4,
        Kind.Not => 5,
        Kind.Flatten => 6,
        Kind.Star => 7,
        Kind.Filter => 8,
        Kind.Dot => 9,
        Kind.OpenBrace or Kind.OpenBracket or Kind.OpenParenthesis => 10,
        _ => 0
    };

    private sealed class Parser(List<Token> tokens)
    {
        // No array has this many positions.
        private const long Far = 1_000_000_000_000;

        private int _position;
        private int _nesting;

        private Kind Next => tokens[_position].Kind;

        internal Node Run()
        {
            var root = Expression(0);
            Take(Kind.End);
            return root;
        }

        private Token Take() => tokens[_position++];

        private Token Take(Kind kind) => Next == kind ? Take() : throw Unexpected(tokens[_position]);

        private bool Skip(Kind kind)
        {
            if (Next != kind) return false;
            _position++;
            return true;
        }

        private static FormatException Unexpected(Token token) => JmesPathEngine.Unexpected(token.Text, token.Position);

        // Takes all operators that are stronger than the one before the expression.
        private Node Expression(int strength)
        {
            if (++_nesting > MaxNesting) throw new FormatException($"The expression has more than {MaxNesting} nested parts.");
            var node = Start(Take());
            while (Strength(Next) > strength) node = Continue(node, Take());
            _nesting--;
            return node;
        }

        private Node Start(Token token)
        {
            switch (token.Kind)
            {
                case Kind.Name: return Skip(Kind.OpenParenthesis) ? ReadCall(token.Text) : new Member(token.Text);
                case Kind.QuotedName: return new Member((string)token.Value!);
                case Kind.Literal: return new Literal(token.Value);
                case Kind.Current: return Current.Instance;
                case Kind.Not: return new Not(Expression(Strength(Kind.Not)));
                case Kind.Star: return Values(Current.Instance);
                case Kind.OpenBrace: return ReadObject();
                case Kind.OpenBracket when !IsPosition(): return ReadList();
                case Kind.OpenBracket or Kind.Flatten or Kind.Filter: return Continue(Current.Instance, token);
                case Kind.OpenParenthesis:
                    var inner = Expression(0);
                    Take(Kind.CloseParenthesis);
                    return inner;
                default: throw Unexpected(token);
            }
        }

        private Node Continue(Node left, Token token)
        {
            switch (token.Kind)
            {
                case Kind.Dot: return Skip(Kind.Star) ? Values(left) : Chain.Of(left, AfterDot(Kind.Dot));
                case Kind.Pipe: return Chain.Of(left, Expression(Strength(Kind.Pipe)));
                case Kind.Or or Kind.And: return Choice.Of(token.Kind, left, Expression(Strength(token.Kind)));
                case Kind.Equal or Kind.NotEqual or Kind.Less or Kind.LessOrEqual or Kind.Greater or Kind.GreaterOrEqual:
                    return Comparison.Of(token.Kind, left, Expression(Strength(token.Kind)));
                case Kind.Flatten: return Chain.Of(Chain.Of(left, new Flatten()), new Projection(Rest(Kind.Flatten)));
                case Kind.Filter:
                    var condition = Expression(0);
                    Take(Kind.CloseBracket);
                    return Chain.Of(left, new Projection(Rest(Kind.Filter), condition));
                case Kind.OpenBracket when Skip(Kind.Star):
                    Take(Kind.CloseBracket);
                    return Chain.Of(left, new Projection(Rest(Kind.Star)));
                case Kind.OpenBracket: return ReadPosition(left);
                default: throw Unexpected(token);
            }
        }

        private Node Values(Node left) => Chain.Of(Chain.Of(left, new ObjectValues()), new Projection(Rest(Kind.Star)));

        // Everything up to the next weak operator applies to each item of a projection. Only brackets directly behind {...} or
        // [...] apply to the new list, as in the reference implementation: a[*].{b: b}[0] is the first new object. A name
        // finds nothing in a list, so a[*].{b: b}.b applies to each item, as the specification says.
        private Node Rest(Kind projection)
        {
            if (Strength(Next) <= Strength(Kind.Flatten)) return Current.Instance;
            if (Next is Kind.OpenBracket or Kind.Filter) return Expression(Strength(projection));
            if (Next != Kind.Dot) throw Unexpected(tokens[_position]);
            Node rest = Current.Instance;
            while (Skip(Kind.Dot)) rest = Chain.Of(rest, AfterDot(projection));
            return rest;
        }

        private Node AfterDot(Kind previous)
        {
            if (Skip(Kind.OpenBracket)) return ReadList();
            if (Skip(Kind.OpenBrace)) return ReadObject();
            return Next is Kind.Name or Kind.QuotedName or Kind.Star ? Expression(Strength(previous)) : throw Unexpected(tokens[_position]);
        }

        // Tells [0], [1:3] and [*] from a list such as [name, *].
        private bool IsPosition() => Next is Kind.Number or Kind.Colon ||
            (Next == Kind.Star && tokens[_position + 1].Kind == Kind.CloseBracket);

        private Node ReadPosition(Node left)
        {
            var parts = new long?[3];
            var colons = 0;
            while (true)
            {
                if (Next == Kind.Number) parts[colons] = Number(Take().Text);
                if (colons == 2 || !Skip(Kind.Colon)) break;
                colons++;
            }
            // [] without a space is one token.
            if (colons == 0 && parts[0] is null) throw Unexpected(tokens[_position]);
            Take(Kind.CloseBracket);
            if (colons == 0) return Chain.Of(left, new Index(parts[0]!.Value));
            if (parts[2] == 0) throw new FormatException("The step of a slice cannot be 0.");
            return Chain.Of(Chain.Of(left, new Slice(parts[0], parts[1], parts[2] ?? 1)), new Projection(Rest(Kind.Star)));
        }

        private static long Number(string text) =>
            long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                ? Math.Clamp(number, -Far, Far) : text[0] == '-' ? -Far : Far;

        private Node ReadList()
        {
            var items = new List<Node>();
            do { items.Add(Expression(0)); } while (Skip(Kind.Comma));
            Take(Kind.CloseBracket);
            return new NewList(items);
        }

        private Node ReadObject()
        {
            var members = new List<(string, Node)>();
            do
            {
                var name = Next == Kind.QuotedName ? (string)Take().Value! : Take(Kind.Name).Text;
                Take(Kind.Colon);
                members.Add((name, Expression(0)));
            } while (Skip(Kind.Comma));
            Take(Kind.CloseBrace);
            return new NewObject(members);
        }

        private Node ReadCall(string name)
        {
            var arguments = new List<Node>();
            if (!Skip(Kind.CloseParenthesis))
            {
                do { arguments.Add(Skip(Kind.Reference) ? new Reference(Expression(0)) : Expression(0)); } while (Skip(Kind.Comma));
                Take(Kind.CloseParenthesis);
            }
            return Create(name, [.. arguments]);
        }
    }
}
