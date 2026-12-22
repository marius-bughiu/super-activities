namespace Super.Extensions;

/// <summary>
/// Declares an extension supplied by this assembly. The type must be a public, concrete
/// <see cref="IActivityExtension"/> with a public parameterless constructor.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class SuperExtensionAttribute(Type extensionType) : Attribute
{
    public Type ExtensionType { get; } = extensionType ?? throw new ArgumentNullException(nameof(extensionType));
}
