using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>What a value is assigned to. A target such as password says that the value is a credential, so no report shows it.</summary>
internal sealed class AssignmentTarget
{
    // The largest useful target has about 20 values. Thousands of assignments can share a target, so each of its texts is read once.
    private const int MaxValues = 100;
    private readonly Dictionary<object, string?> _names = new(ReferenceEqualityComparer.Instance);

    /// <summary>The credentials that the target of an assignment names. Any other object has none.</summary>
    // Studio writes the target as an expression. Other tools write an object that leads to a variable, an argument or a property,
    // and the name stands somewhere inside.
    // texts: Gets the expressions and names in the target.
    internal string[] Credentials(XamlObject owner, List<XamlText>? texts = null)
    {
        // The member To of a transition is the next state with all its activities. An activity of .NET, such as InvokeMethod, computes
        // its Result from the other values. Other activities also have a Result, but mostly a title or the name of an asset.
        if (owner.Type is { IsActivityType: true, Text: "Transition" }) return [];
        if ((owner.Original.Member("To") ?? (owner.Type.IsActivityType ? owner.Original.Member("Result") : null)) is not { } target) return [];
        var found = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<XamlObject>();
        var open = new Stack<XamlValue>();
        int count = 0;
        if (!Add(target)) return ["password"];
        while (open.TryPop(out var value))
        {
            if (value.Key is { } key) Name(key.Text);
            // The type of a variable says nothing about its value.
            if (value is XamlText { Kind: not TextKind.Type } text)
            {
                Name(text);
                texts?.Add(text);
            }
            if (value is XamlReference reference) Name(reference.Name);
            if (((value as XamlReference)?.Target ?? value as XamlObject)?.Original is not { } item || !seen.Add(item)) continue;
            Name(item.Name);
            // Neither does its default value.
            bool variable = item.Type is { IsActivityType: true, Text: "Variable" };
            foreach (var member in item.Members)
                if ((!variable || member.Key == "Name") && !Add(member)) return ["password"];
        }
        return [.. found];

        // False if the target is too large. Rather hide too much then.
        bool Add(XamlMember member)
        {
            foreach (var item in member.Items)
            {
                if (++count > MaxValues) return false;
                open.Push(item);
            }
            return true;
        }

        // name: A text or an expression.
        void Name(object? name)
        {
            if (name == null) return;
            if (!_names.TryGetValue(name, out string? credential)) _names[name] = credential = name is XamlText text ? SafeText.Credential(text) : SafeText.Credential((string)name);
            if (credential != null) found.Add(credential);
        }
    }
}
