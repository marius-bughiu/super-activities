namespace Super.Cli.Xaml;

/// <summary>
/// A type as the XAML names it. Key is the same for every prefix and for every spelling that the workflow
/// schema treats as one type. Text is the short name for a reader.
/// </summary>
internal sealed record XamlTypeName(string Key, string Text)
{
    internal const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    internal const string Activities = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private const string Clr = "clr-namespace:";
    private const string Core = ";core";
    private const int MaxNesting = 32, MaxLength = 10_000;

    // Windows - Legacy, Windows and cross-platform projects name another assembly for the same core types.
    private static readonly HashSet<string> CoreAssemblies =
        new(StringComparer.OrdinalIgnoreCase) { "mscorlib", "System.Private.CoreLib", "System.Runtime", "netstandard" };
    private static readonly HashSet<string> Primitives = new(StringComparer.Ordinal)
    {
        "Object", "Boolean", "Char", "String", "Decimal", "Single", "Double", "Int16", "Int32", "Int64", "TimeSpan", "Uri", "Byte"
    };

    internal static string Namespace(string name, string local)
    {
        if (name == Xaml) return Primitives.Contains(local) ? Clr + "System" + Core : name;
        if (!name.StartsWith(Clr, StringComparison.Ordinal)) return name;
        var parts = name.Split(";assembly=", 2);
        if (parts.Length < 2) return name;
        if (parts[1] == "System.Activities" && parts[0] is Clr + "System.Activities" or Clr + "System.Activities.Statements" or Clr + "System.Activities.Expressions"
            or Clr + "Microsoft.VisualBasic.Activities" or Clr + "Microsoft.CSharp.Activities") return Activities;
        return CoreAssemblies.Contains(parts[1]) ? parts[0] + Core : name;
    }

    internal static XamlTypeName Of(string ns, string local) => new($"{{{Namespace(ns, local)}}}{local}", local);

    internal bool IsActivityType => Key.StartsWith("{" + Activities + "}", StringComparison.Ordinal);
    internal bool IsXaml => Key.StartsWith("{" + Xaml + "}", StringComparison.Ordinal);
    internal bool IsPrimitive => Key.StartsWith("{" + Clr + "System" + Core + "}", StringComparison.Ordinal) && Primitives.Contains(Text);

    /// <summary>Reads a list such as "x:String, scg:List(x:Int32)". Returns null for any other text.</summary>
    internal static IReadOnlyList<XamlTypeName>? Parse(string text, Func<string, string?> prefixes)
    {
        if (text.Length > MaxLength) return null;
        int position = 0;
        var list = List(0);
        return position == text.Length ? list : null;

        List<XamlTypeName>? List(int depth)
        {
            var types = new List<XamlTypeName>();
            while (depth < MaxNesting && One(depth) is { } type)
            {
                types.Add(type);
                if (position == text.Length || text[position] != ',') return types;
                position++;
            }
            return null;
        }

        XamlTypeName? One(int depth)
        {
            Space();
            string name = Word();
            string prefix = "";
            if (position < text.Length && text[position] == ':')
            {
                position++;
                (prefix, name) = (name, Word());
            }
            if (name.Length == 0 || prefixes(prefix) is not { } ns) return null;
            var type = Of(ns, name);
            if (position < text.Length && text[position] == '(')
            {
                position++;
                if (List(depth + 1) is not { } arguments || position == text.Length || text[position++] != ')') return null;
                type = type.With(arguments);
            }
            int start = position;
            while (position < text.Length && text[position] == '[')
            {
                position = text.IndexOf(']', position) + 1;
                if (position == 0) return null;
            }
            string array = text[start..position];
            Space();
            return array.Length == 0 ? type : new(type.Key + array, type.Text + array);
        }

        string Word()
        {
            int start = position;
            while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '_' or '.' or '`' or '+')) position++;
            return text[start..position];
        }

        void Space()
        {
            while (position < text.Length && text[position] is ' ' or '\t' or '\n' or '\r') position++;
        }
    }

    internal XamlTypeName With(IReadOnlyList<XamlTypeName> arguments) =>
        new($"{Key}({string.Join(",", arguments.Select(type => type.Key))})", $"{Text}({string.Join(", ", arguments.Select(type => type.Text))})");
}
