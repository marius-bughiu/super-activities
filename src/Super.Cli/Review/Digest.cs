using System.Text;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

// Tree: Null for a file that could not be read.
internal sealed record DigestFile(string Path, WorkflowTree? Tree, string? Problem);

/// <summary>An outline of workflows with one line for each activity.</summary>
internal sealed class Digest(IReadOnlyList<string> project, IReadOnlyList<DigestFile> files)
{
    private const int MaxValue = 120, MaxProperties = 12;
    private readonly Dictionary<WorkflowTree, ValueDiff> _values = [];
    private int _properties, _activities;

    internal IReadOnlyList<DigestFile> Files => files;

    /// <summary>
    /// The outline in at most limit UTF-8 bytes. It first leaves out property values, then the innermost
    /// activities of all files, then the activities of the last files.
    /// </summary>
    internal string Write(int limit)
    {
        const int reserve = 300; // For the last line.
        int depth = files.Select(file => file.Tree == null ? 0 : Depth(file.Tree)).DefaultIfEmpty().Max();
        string full = Render(int.MaxValue, true);
        if (_properties == 0 && Size(full) <= limit) return full;
        if (Size(full) <= limit - reserve) return Close(full, int.MaxValue);
        int low = 0, high = depth;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Size(Render(middle, false)) <= limit - reserve) low = middle;
            else high = middle - 1;
        }
        string text = Render(low, false);
        if (Size(text) <= limit - reserve) return Close(text, low, properties: true);
        // Even one line for each file is too much.
        var lines = new StringBuilder();
        int size = 0, count = 0;
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            size += Encoding.UTF8.GetByteCount(line) + 1;
            if (size > limit - reserve) break;
            lines.Append(line).Append('\n');
            count++;
        }
        int rest = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - count;
        return Close(lines.ToString(), 0, properties: true, rest);

        string Close(string content, int level, bool properties = false, int cut = 0)
        {
            var missing = new List<string>();
            if (properties) missing.Add("property values");
            else if (_properties > 0) missing.Add(DiffText.Count(_properties, "property value"));
            if (_activities > 0) missing.Add(level == 0 ? "all activities" : $"{DiffText.Count(_activities, "activity")} below level {level}");
            if (cut > 0) missing.Add(DiffText.Count(cut, "more line"));
            return content + $"Left out: {string.Join(", ", missing)}." + (properties ? " Use one file or a higher --max-size." : "") + "\n";
        }
    }

    private static int Size(string text) => Encoding.UTF8.GetByteCount(text);

    private static int Depth(WorkflowTree tree)
    {
        var depths = new Dictionary<WorkflowNode, int>();
        foreach (var node in tree.Nodes) depths[node] = node.Parent == null ? 1 : depths[node.Parent] + 1;
        return depths.Values.DefaultIfEmpty().Max();
    }

    private string Render(int depth, bool properties)
    {
        (_properties, _activities) = (0, 0);
        var text = new StringBuilder();
        ValueDiff values = null!;
        foreach (string line in project) text.Append(line).Append('\n');
        foreach (var file in files)
        {
            if (file.Tree is not { } tree)
            {
                text.Append(Plain(file.Path)).Append(": not readable. ").Append(file.Problem).Append('\n');
                continue;
            }
            values = _values.TryGetValue(tree, out var known) ? known : _values[tree] = new(static (_, _) => false, flow: CredentialFlow.Of(tree));
            text.Append(Plain(file.Path)).Append(": ").Append(DiffText.Count(tree.Nodes.Count, "activity")).Append('\n');
            foreach (var argument in tree.Arguments)
                text.Append($" {argument.Direction.ToLowerInvariant()} {Plain(argument.Name)} {Plain(argument.Type)}{Note(argument.Annotation)}{Default(argument)}\n");
            var invoked = tree.Nodes.Where(node => node.Source.Text("WorkflowFileName") != null).SelectMany(node => values.Compare(null, node))
                .Where(property => property is { Name: "WorkflowFileName", After: XamlText }).Select(property => Hidden(property) ?? Plain(((XamlText)property.After!).Source)).Distinct(StringComparer.Ordinal).ToArray();
            if (invoked.Length > 0) text.Append(" invokes ").AppendJoin(", ", invoked).Append('\n');
            if (tree.Annotation != null) text.Append($"{Note(tree.Annotation)}\n");
            if (tree.Root != null) Node(tree.Root, 1);
        }
        return text.ToString();

        void Node(WorkflowNode node, int level)
        {
            if (level > depth)
            {
                _activities += 1 + node.Children.Sum(CountAll);
                return;
            }
            // A step of a flowchart only connects its activity to the next step.
            var (shown, step) = node is { IsFlowStep: true, Children: [var action] } ? (action, node) : (node, null);
            text.Append(' ', level);
            if (node.Slot.Length > 0) text.Append(Plain(node.Slot)).Append(": ");
            if (node.Source.Key is { } key) text.Append(Plain(key.HasOwnType || key.Source.Length == 0 ? key.Index : key.Source)).Append(": ");
            text.Append(Plain(shown.Type));
            if (shown.Source.Text(XamlObject.TypeArguments) is { } types) text.Append('(').Append(Plain(types.Text)).Append(')');
            if (shown.DisplayName is { } name) text.Append(' ').Append(Quote(name));
            text.Append(" @").Append(shown.Line).Append(Note(shown.Source.Annotation));
            if (step != null) Properties(step);
            Properties(shown);
            text.Append('\n');
            foreach (var variable in shown.Variables)
                text.Append(' ', level + 1).Append($"var {Plain(variable.Name)} {Plain(variable.Type)}{Note(variable.Annotation)}{Default(variable)}\n");
            foreach (var child in shown.Children) Node(child, level + 1);
        }

        void Properties(WorkflowNode node)
        {
            if (!properties && !node.IsGraph) return;
            var set = values.Compare(null, node).Where(property => !property.Name.EndsWith("TypeArguments", StringComparison.Ordinal) && property.After is not XamlText { Kind: TextKind.Null }).ToArray();
            foreach (var property in set.Take(MaxProperties)) text.Append(' ').Append(Plain(property.Name)).Append('=').Append(Value(property));
            _properties += Math.Max(0, set.Length - MaxProperties);
        }

        string Default(WorkflowItem item) => string.Concat(values.Compare(null, item)
            .Where(property => property.After is not XamlText { Kind: TextKind.Null })
            .Select(property => property.Name == "Default" ? " = " + Value(property) : $" {Plain(property.Name)}={Value(property)}"));
    }

    private static int CountAll(WorkflowNode node) => 1 + node.Children.Sum(CountAll);

    private static string Note(string? annotation) => annotation == null ? "" : " note " + Quote(annotation);

    private static string? Hidden(PropertyChange property) => SafeText.Secret(property, property.After) is { } secret ? $"(hidden: {secret})" : null;

    private static string Value(PropertyChange property) => Hidden(property) ?? property.After switch
    {
        // Brackets tell an expression from a text in both languages.
        XamlText { IsExpression: true } text => $"[{Short(text.Text)}]",
        XamlText text when text.Text.Contains(' ') || text.Text.StartsWith('[') || text.Text.Length == 0 => $"\"{Short(text.Text)}\"",
        XamlText text => Short(text.Text),
        XamlReference reference => "-> " + Quote(reference.Label),
        _ => "(object)"
    };

    private static string Short(string text) => SafeText.Visible(SafeText.Cut(text, 0, MaxValue));
    internal static string Plain(string text) => SafeText.Secret(text) is { } secret ? $"(hidden: {secret})" : Short(text);
    internal static string Quote(string text) => SafeText.Secret(text) is { } secret ? $"(hidden: {secret})" : $"\"{Short(text)}\"";
}
