using System.Globalization;
using System.Text;

namespace Super.Activities;

/// <summary>
/// Writes the text of a parsed template. The limits count steps and characters instead of seconds,
/// so a template that works on one machine works on every other.
/// </summary>
internal sealed class TemplateRenderer(string activity, CultureInfo? culture, bool strict, bool encode)
{
    internal const int DefaultSteps = 10_000_000;
    internal const int DefaultOutput = 20_000_000;
    private readonly StringBuilder _output = new();
    // Where the current step is, for an error.
    private TemplatePlace _at;
    private int _steps;

    internal int MaxSteps { get; init; } = DefaultSteps;
    internal int MaxOutput { get; init; } = DefaultOutput;

    /// <summary>The data of a place in the template. Inside of an #each block it is one item of the list.</summary>
    private sealed record Scope(object? Value, Scope? Outer = null, object? Key = null, int Index = 0, bool Last = false, bool IsItem = false);

    internal string Render(IReadOnlyList<TemplateNode> nodes, object? data)
    {
        Write(nodes, new(TemplateValue.Unwrap(data)));
        return _output.ToString();
    }

    private void Write(IReadOnlyList<TemplateNode> nodes, Scope scope)
    {
        foreach (var node in nodes)
        {
            Count(node.At);
            switch (node)
            {
                case TextNode text: Append(text.Text, encoded: text.Encoded && encode); break;
                case ValueNode tag: Write(tag, scope); break;
                case IncludeNode include: Write(include.Body, scope); break;
                case EachNode each: Write(each, scope); break;
                case ChoiceNode choice:
                    var chosen = choice.Otherwise;
                    foreach (var branch in choice.Branches)
                    {
                        // The node itself counts for the first condition.
                        if (branch != choice.Branches[0]) Count(branch.At);
                        var value = Find(branch.Path, scope);
                        if ((TemplateValue.IsTrue(value) ?? throw Failure(Unreadable(branch.Path, value!))) == branch.Negated) continue;
                        chosen = branch.Body;
                        break;
                    }
                    Write(chosen, scope);
                    break;
            }
        }
    }

    private void Write(ValueNode node, Scope scope)
    {
        if (Find(node.Path, scope) is not { } value) return;
        if (!TemplateValue.IsSimple(value))
        {
            throw Failure(TemplateValue.List(value) != null || TemplateMap.Of(value) != null
                ? $"{Name(node.Path)} has several values. Use {{{{#each}}}} or the name of one of them." : Unreadable(node.Path, value));
        }
        var text = TemplateValue.Write(value, node.Format, culture, out var mistake);
        if (mistake != null) throw Failure(mistake);
        Append(text, encoded: encode && !node.Raw);
    }

    private void Write(EachNode node, Scope scope)
    {
        var value = Find(node.Path, scope);
        IEnumerable<(object? Key, object? Value)> entries = [];
        if (value != null)
        {
            if (TemplateValue.List(value) is { } list) entries = list.Cast<object?>().Select(item => ((object?)null, item));
            else if (TemplateMap.Of(value) is { } map) entries = (map.IsUnordered ? Sort(map.Entries, node.Path) : map.Entries).Select(entry => ((object?)entry.Key, entry.Value));
            else throw Failure(TemplateValue.IsSimple(value) ? $"{Name(node.Path)} is a single value and not a list." : Unreadable(node.Path, value));
        }
        using var reader = entries.GetEnumerator();
        var more = reader.MoveNext();
        if (!more) Write(node.Otherwise, scope);
        for (int index = 0; more; index++)
        {
            var (key, item) = reader.Current;
            more = reader.MoveNext();
            Count(node.At);
            Write(node.Body, new(TemplateValue.Unwrap(item), scope, TemplateValue.Unwrap(key), index, !more, IsItem: true));
        }
    }

    // The number 1 and the text "1" have the same text, so the type decides next. The last one separates a text from a JSON value with this text.
    private IEnumerable<(object Key, object? Value)> Sort(IEnumerable<(object Key, object? Value)> entries, TemplatePath path) => entries
        .OrderBy(entry => TemplateValue.SortText(entry.Key) ?? throw Failure(Unreadable(path, entry.Key)), StringComparer.Ordinal)
        .ThenBy(entry => TemplateValue.Unwrap(entry.Key)?.GetType().FullName, StringComparer.Ordinal)
        .ThenBy(entry => entry.Key.GetType().FullName, StringComparer.Ordinal);

    private object? Find(TemplatePath path, Scope scope)
    {
        for (int i = 0; i < path.Up; i++)
            scope = scope.Outer ?? throw Failure($"{Name(path)} leads out of the data. Only #each adds a level.");
        if (path.Special != null)
        {
            if (!scope.IsItem) throw Failure($"{Name(path)} exists only inside of an #each block.");
            if (path.Special == "key") return scope.Key ?? throw Failure("\"@key\" exists only for the names of a dictionary, a JSON object or a data row.");
            return path.Special switch
            {
                "index" => scope.Index,
                "number" => scope.Index + 1,
                "first" => scope.Index == 0,
                _ => scope.Last
            };
        }
        var value = scope.Value;
        foreach (var name in path.Names)
        {
            object? next = null;
            var found = false;
            if (value != null)
            {
                if (TemplateMap.Of(value) is { } map) found = map.TryGet(name, out next);
                else if (TemplateValue.List(value) is { } list)
                {
                    if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    {
                        foreach (var item in list)
                        {
                            if (index-- == 0)
                            {
                                (found, next) = (true, item);
                                break;
                            }
                            Count(_at);
                        }
                    }
                }
                else if (!TemplateValue.IsSimple(value)) throw Failure(Unreadable(path, value));
            }
            if (!found)
            {
                if (!strict) return null;
                throw Failure($"{ValueText.Describe(name)}{(path.Names.Count > 1 ? $" in {Name(path)}" : "")} is not in the data. Names are case-sensitive.");
            }
            value = TemplateValue.Unwrap(next);
        }
        return value;
    }

    private void Append(string text, bool encoded)
    {
        // Check first, because a long value could need more memory than there is.
        if (text.Length <= MaxOutput - _output.Length)
        {
            if (encoded) TemplateValue.Encode(_output, text, MaxOutput);
            else _output.Append(text);
            if (_output.Length <= MaxOutput) return;
        }
        throw Failure(FormattableString.Invariant($"The result has more than {MaxOutput:N0} characters."));
    }

    private void Count(TemplatePlace at)
    {
        _at = at;
        if (++_steps > MaxSteps) throw Failure(FormattableString.Invariant($"The template needs more than {MaxSteps:N0} steps."));
    }

    private static string Name(TemplatePath path) => ValueText.Describe(path.Text);

    private static string Unreadable(TemplatePath path, object value) => $"{Name(path)} reads a value of type {value.GetType()}. " +
        "A template reads only text, numbers, dates, Booleans, lists, dictionaries, JSON objects, data rows and data tables.";

    private TemplateException Failure(string message) => new(activity, [_at.Error(message)]);
}
