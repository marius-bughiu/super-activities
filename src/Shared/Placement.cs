namespace Super.Shared;

// Keep Studio's analyzer and the offline XAML reader on the same placement rule.
// The adapters supply direct children and explicit graph edges, never descendants.
internal static class Placement
{
    internal const string Sequence = "System.Activities.Statements.Sequence";
    internal const string FlowStep = "System.Activities.Statements.FlowStep";
    private const string Disabled = "UiPath.Core.Activities.CommentOut";

    internal static string? TypeName(string? type) => type?.Split(',', 2)[0].Trim();
    internal static bool IsDisabled(string? type) => TypeName(type) == Disabled;

    internal static bool IsSuperInitialize(string? type)
    {
        if (type == null) return false;
        var parts = type.Split(',', 3, StringSplitOptions.TrimEntries);
        return parts[0] == "Super.Extensions.SuperInitialize" &&
            (parts.Length == 1 || string.Equals(parts[1], "Super.Extensions", StringComparison.OrdinalIgnoreCase));
    }

    internal static T? First<T>(T? start, Func<T, string?> type, Func<T, IEnumerable<T>?> children)
        where T : class =>
        start != null && TypeName(type(start)) == Sequence
            ? children(start)?.FirstOrDefault(child => !IsDisabled(type(child)))
            : start;

    // Step over empty and disabled actions only while the path is unambiguous.
    // A decision, a cycle or a disconnected node cannot establish placement.
    internal static T? FlowAction<TNode, T>(TNode? node, Func<TNode, string?> nodeType,
        Func<TNode, T?> action, Func<T, string?> type, Func<TNode, TNode?> next)
        where TNode : class where T : class
    {
        var visited = new HashSet<TNode>(ReferenceEqualityComparer.Instance);
        while (node != null && visited.Add(node) && TypeName(nodeType(node)) == FlowStep)
        {
            if (action(node) is { } child && !IsDisabled(type(child))) return child;
            node = next(node);
        }
        return null;
    }
}
