using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Scan;

// Name: What receives the text, or null. A password is often only known by it.
internal readonly record struct LiteralText(string Text, string? Name, int Line);

/// <summary>
/// The constant texts of a workflow or of code: properties, defaults, annotations, comments and the literals inside
/// expressions. Disabled activities count too, because the published package contains them.
/// </summary>
internal static class LiteralReader
{
    internal static List<LiteralText> Xaml(string text)
    {
        var result = new List<LiteralText>();
        Read(XamlObjectReader.Read(text), null, result);
        return result;
    }

    internal static List<LiteralText> Code(string text)
    {
        var result = new List<LiteralText>();
        var starts = new List<int> { 0 };
        for (int i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) starts.Add(i + 1);
        AddCode(text, csharp: true, null, LineOf, result);
        return result;

        // Without an exact match, the search returns the complement of the next start.
        int LineOf(int position)
        {
            int index = starts.BinarySearch(position);
            return index < 0 ? ~index : index + 1;
        }
    }

    private static void AddCode(string source, bool csharp, string? name, Func<int, int> line, List<LiteralText> result)
    {
        var expression = new Expression(source, csharp);
        foreach (var literal in expression.Literals)
            result.Add(new(literal.Text, literal.Name ?? (literal.IsValue ? name : null), line(literal.Position)));
        foreach (var comment in expression.CommentTokens) result.Add(new(comment.Value, null, line(comment.Position)));
    }

    // name: What the object around this one is called, for the content of a list or an argument
    private static void Read(XamlObject source, string? name, List<LiteralText> result)
    {
        if (source.Annotation is { } annotation) result.Add(new(annotation, null, source.Line));
        // <Variable Name="password" Default="..." />, <Property Name="password">, and an entry with a key and a value.
        string? label = (source.Text("Name") ?? source.Text("Key"))?.Text;
        // An assignment stores its value under the name of a variable, a property or a dictionary key.
        string? target = source.Text("To") is { } to ? new Expression(to.Text + "=\"\"", to.Kind == TextKind.CSharp).Literals.LastOrDefault().Name : null;
        bool code = source.Type.Text == "InvokeCode", csharp = code && source.Text("Language")?.Text.StartsWith("CS", StringComparison.OrdinalIgnoreCase) == true;
        foreach (var member in source.Members)
        {
            // Images of UI targets are long and never hold text.
            if (member.Key == XamlObject.TypeArguments || member.Name.EndsWith("Base64", StringComparison.Ordinal) || XamlObjectReader.IsCapture(member.Name)) continue;
            string? own = member.Key == XamlObject.Content || member.Key == XamlObjectReader.ContentMember(source.Type) ? label ?? name
                : member.Name switch
                {
                    "Value" => target ?? label ?? name,
                    "Default" => label,
                    _ => member.Name[(member.Name.LastIndexOf('.') + 1)..]
                };
            foreach (var item in member.Items)
            {
                string? key = item.Key?.Text ?? own;
                int line = item.Line > 0 ? item.Line : source.Line;
                if (item is XamlObject child) Read(child, key, result);
                else if (item is not XamlText { Kind: not (TextKind.Type or TextKind.Null) } value) continue;
                else if (value.IsExpression) AddCode(value.Text, value.Kind == TextKind.CSharp, key, _ => line, result);
                else if (code && member.Name == "Code") AddCode(value.Text, csharp, null, _ => line, result);
                else result.Add(new(value.Text, HoldsText(value) ? key : null, line));
            }
        }
    }

    // "Is password" is a switch, whatever its name says. An attribute has no type, so its value has to tell.
    private static bool HoldsText(XamlText value) => value.Type is { } type
        ? type.Text.Contains("String", StringComparison.Ordinal) || type.Text.Contains("Object", StringComparison.Ordinal)
        : value.Kind != TextKind.Markup && !bool.TryParse(value.Text, out _);
}
