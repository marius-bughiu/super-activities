namespace Super.Extensions;

/// <summary>
/// Metadata for a legacy custom host's attached property. For new extensions, use the
/// Activity rules project setting and read <c>ExtensionExecutionContext.Settings</c>.
/// </summary>
public sealed class ExtensionPropertyDefinition
{
    public ExtensionPropertyDefinition(string name, Type type)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Type = type ?? throw new ArgumentNullException(nameof(type));
    }

    /// <summary>Plain property name. Must not contain '.' (it becomes a XAML attachable member name).</summary>
    public string Name { get; }

    public Type Type { get; }

    public object? DefaultValue { get; init; }

    /// <summary>Maps to <see cref="System.ComponentModel.CategoryAttribute"/> in a property grid.</summary>
    public string? Category { get; init; }

    /// <summary>Maps to <see cref="System.ComponentModel.DescriptionAttribute"/> in a property grid.</summary>
    public string? Description { get; init; }

    public bool Browsable { get; init; } = true;
}
