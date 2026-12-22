namespace Super.Extensions;

/// <summary>
/// Declares an extension supplied by this assembly. The type must be a public, concrete
/// <c>IActivityObserver</c> or <c>IActivityExtension</c> with a public parameterless constructor.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class SuperExtensionAttribute(Type extensionType) : Attribute
{
    /// <summary>Implementation type to activate for each workflow instance.</summary>
    public Type ExtensionType { get; } = extensionType ?? throw new ArgumentNullException(nameof(extensionType));
}
