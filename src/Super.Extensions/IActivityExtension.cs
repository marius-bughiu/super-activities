using System.Activities;

namespace Super.Extensions;

/// <summary>
/// Implemented by a plugin author to extend existing activities without modifying their source.
/// Declare the type with <see cref="SuperExtensionAttribute"/> or pass an instance to a host.
/// A dispatcher reports tracking records it can match to the workflow definition.
/// Register design-time properties separately with <c>SuperExtensions.EnableDesignTime</c>.
/// </summary>
public interface IActivityExtension
{
    /// <summary>Unique, stable identifier for this extension.</summary>
    string Name { get; }

    /// <summary>
    /// The CLR type that owns this extension's attached properties. Each extension should use a
    /// distinct type so property names never collide and so XAML renders as
    /// <c>&lt;ns:DeclaringType.PropertyName&gt;</c>. Typically the extension's own type.
    /// </summary>
    Type DeclaringType { get; }

    /// <summary>
    /// XAML namespace mapping for <see cref="DeclaringType"/>, e.g.
    /// <c>clr-namespace:My.Plugins;assembly=My.Plugins</c>. Used when serializing/deserializing.
    /// </summary>
    string XmlNamespace { get; }

    /// <summary>Returns true for activities this extension should augment.</summary>
    bool AppliesTo(Activity activity);

    /// <summary>The extra properties this extension contributes.</summary>
    IReadOnlyList<ExtensionPropertyDefinition> Properties { get; }

    /// <summary>
    /// Return true if this extension needs each activity's argument values captured (extra overhead).
    /// When any selected extension opts in, <see cref="SuperInitialize"/> requests arguments as it
    /// attaches the dispatcher. Every applicable extension can see the same filtered live values in
    /// <see cref="ExtensionExecutionContext.Arguments"/>. Apply the run's redaction rules before export.
    /// A dispatcher that was in place before (registered by the host with UseSuperExtensions, or attached
    /// earlier without capture) keeps its own setting; Super Initialize then logs a warning naming the
    /// extensions that get no values.
    /// </summary>
    bool CapturesArguments => false;

    /// <summary>
    /// Observes an Executing record when the runtime flushes it. The activity body may already
    /// have run. This callback cannot veto execution.
    /// </summary>
    void OnBeforeExecute(ExtensionExecutionContext context);

    /// <summary>Observes delivered completion records, including Closed, Faulted and Canceled.</summary>
    void OnAfterExecute(ExtensionExecutionContext context);
}
