using System.Activities;

namespace Super.Extensions;

/// <summary>
/// Implemented by a plugin author to extend existing activities without modifying their source.
/// Declare the type with <see cref="SuperExtensionAttribute"/> or pass an instance to a host.
/// A dispatcher reports tracking records it can match to the workflow definition.
/// Read per-activity settings from <c>ExtensionExecutionContext.Settings</c> in the callbacks.
/// </summary>
public interface IActivityExtension
{
    /// <summary>Unique, stable identifier for this extension.</summary>
    string Name { get; }

    /// <summary>Owner of legacy attached values in a custom host.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    Type DeclaringType => GetType();

    /// <summary>Legacy namespace metadata. Extensions using project settings need no XAML mapping.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    string XmlNamespace => string.Empty;

    /// <summary>Returns true for activities this extension should augment.</summary>
    bool AppliesTo(Activity activity);

    /// <summary>Legacy attached members for hosts using the custom property descriptor and XAML reader.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    /// <summary>
    /// Return true if this extension needs each activity's argument values captured (extra overhead).
    /// When any selected extension opts in, <see cref="SuperInitialize"/> enables reading arguments
    /// after binding. Buffered activity records have no values. Every applicable extension can see the same filtered live values in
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
