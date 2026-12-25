using System.Globalization;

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
    /// <summary>The keys of types that this tool knows.</summary>
    internal const string String = "{" + Clr + "System" + Core + "}String", List = "{" + Clr + "System.Collections.Generic" + Core + "}List",
        Dictionary = "{" + Clr + "System.Collections.Generic" + Core + "}Dictionary", SortedDictionary = "{" + Clr + "System.Collections.Generic" + Core + "}SortedDictionary",
        Collection = "{" + Clr + "System.Collections.ObjectModel" + Core + "}Collection", AssemblyReference = "{" + Activities + "}AssemblyReference";
    private const int MaxNesting = 32, MaxLength = 10_000;

    // The types of System.Activities that have a meaning for this tool. A file can use their namespace instead of the address.
    // A type in the wrong one does not load.
    private static readonly Dictionary<string, HashSet<string>> Known = new(StringComparer.Ordinal)
    {
        [Clr + "System.Activities"] = ["Activity", "ActivityBuilder", "Variable", "InArgument", "OutArgument", "InOutArgument", "DelegateInArgument", "DelegateOutArgument",
            "ActivityAction", "ActivityFunc", "RequiredArgumentAttribute", "OverloadGroupAttribute"],
        [Clr + "System.Activities.Statements"] = ["Sequence", "Flowchart", "FlowStep", "FlowDecision", "FlowSwitch", "StateMachine", "State", "Transition", "Parallel", "ParallelForEach", "Pick", "PickBranch",
            "Switch", "If", "While", "DoWhile", "ForEach", "TryCatch", "Catch", "Throw", "Rethrow", "Assign", "WriteLine", "Delay", "InvokeMethod", "InvokeAction", "InvokeDelegate", "NoPersistScope",
            "TransactionScope", "CompensableActivity", "CancellationScope", "HandleScope", "AddToCollection", "RemoveFromCollection", "ExistsInCollection", "ClearCollection"],
        [Clr + "System.Activities.Expressions"] = ["Literal", "TextExpression", "AssemblyReference", "InvokeFunc", "New", "NewArray", "VariableValue", "VariableReference", "DelegateArgumentValue",
            "DelegateArgumentReference", "IndexerReference", "ValueTypeIndexerReference", "MultidimensionalArrayItemReference"],
        [Clr + "Microsoft.VisualBasic.Activities"] = ["VisualBasic", "VisualBasicValue", "VisualBasicReference"],
        [Clr + "Microsoft.CSharp.Activities"] = ["CSharpValue", "CSharpReference"]
    };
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
        // The types for expressions moved to UiPath.Workflow. The loader finds them under both names, and Studio writes the older one.
        if (Known.TryGetValue(parts[0], out var known) && known.Contains(local) && (parts[1] == "System.Activities" || parts[1] == "UiPath.Workflow" && parts[0].StartsWith(Clr + "Microsoft.", StringComparison.Ordinal)))
            return Activities;
        return FrameworkTypes.Contains(parts[1], parts[0][Clr.Length..], local) ? parts[0] + Core : name;
    }

    internal static XamlTypeName Of(string ns, string local) => new($"{{{Namespace(ns, local)}}}{local}", local);

    internal bool IsActivityType => Key.StartsWith("{" + Activities + "}", StringComparison.Ordinal);
    internal bool IsXaml => Key.StartsWith("{" + Xaml + "}", StringComparison.Ordinal);
    internal bool IsPrimitive => Key.StartsWith("{" + Clr + "System" + Core + "}", StringComparison.Ordinal) && Primitives.Contains(Text);

    /// <summary>Reads a list such as "x:String, scg:List(x:Int32)". Returns null for any other text.</summary>
    internal static IReadOnlyList<XamlTypeName>? Parse(string text, Func<string, string?> prefixes)
    {
        // Only a name that stands alone can be a class inside another one, such as local:Order+Line.
        if (text.Length > MaxLength || text.Contains('+') && !text.All(c => IsNameChar(c, first: false) || c is '.' or '+' or ':')) return null;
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
            if (name.Length > 0 && position < text.Length && text[position] == ':')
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
            Space();
            int start = position;
            while (position < text.Length && text[position] == '[')
            {
                do position++;
                while (position < text.Length && text[position] is ',' or ' ');
                if (position == text.Length || text[position++] != ']') return null;
            }
            string array = text[start..position].Replace(" ", "");
            Space();
            // The address of XAML has no arrays. A file with x:String[] instead of s:String[] does not load.
            return array.Length == 0 ? type : new((ns == Xaml ? $"{{{ns}}}{name}" : type.Key) + array, type.Text + array);
        }

        string Word()
        {
            int start = position;
            while (position < text.Length && (IsNameChar(text[position], position == start) || position > start && text[position] is '.' or '+')) position++;
            return text[start..position];
        }

        void Space()
        {
            while (position < text.Length && text[position] is ' ' or '\t' or '\n' or '\r') position++;
        }
    }

    /// <summary>The key of a member such as s:String.Empty, which <see cref="Parse"/> reads as one name. Its type has the same key as in any other place.</summary>
    internal static string MemberKey(string key)
    {
        int end = key.LastIndexOf('}'), dot = key.IndexOf('.', end + 1);
        return dot < 0 ? key : Of(key[1..end], key[(end + 1)..dot]).Key + key[dot..];
    }

    /// <summary>Whether a reader of XAML accepts the text as the name of a type, a property or an object.</summary>
    internal static bool IsName(string text) => text.Length > 0 && !text.Where((c, at) => !IsNameChar(c, at == 0)).Any();

    private static bool IsNameChar(char value, bool first) => value == '_' || char.IsLetter(value)
        || !first && (char.IsDigit(value) || char.GetUnicodeCategory(value) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);

    internal XamlTypeName With(IReadOnlyList<XamlTypeName> arguments) =>
        new($"{Key}({string.Join(",", arguments.Select(type => type.Key))})", $"{Text}({string.Join(", ", arguments.Select(type => type.Text))})");
}
