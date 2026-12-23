using System.Activities;
using System.Runtime.CompilerServices;

namespace Super.Extensions;

/// <summary>
/// Wires extensions into host dispatchers. Each running
/// workflow has its own immutable registry, accessible through <see cref="ForRun"/>.
/// </summary>
public static partial class SuperExtensions
{
    private static readonly object _gate = new();
    private static ExtensionRegistry _defaults = ExtensionRegistry.ForHost(Array.Empty<IActivityExtension>());
    private static ExtensionRegistry? _designExtensions;

    // Internal bootstrap hooks used by the framework tests. A running dispatcher never
    // observes later changes. Public host registration is scoped to an invoker or application.
    internal static ExtensionRegistry Defaults => Volatile.Read(ref _defaults);

    internal static void Register(IActivityExtension extension)
    {
        lock (_gate) _defaults = ExtensionRegistry.ForHost(Defaults.Append(extension));
    }

    internal static void Clear()
    {
        lock (_gate)
        {
            _defaults = ExtensionRegistry.ForHost(Array.Empty<IActivityExtension>());
            _designExtensions = null;
        }
    }

    /// <summary>Legacy design-time extensions. Use <see cref="ForRun"/> for a running workflow.</summary>
    public static IReadOnlyList<IActivityExtension> All => Volatile.Read(ref _designExtensions) ?? Defaults;

    /// <summary>Reads an extension's name; false when the getter throws.</summary>
    internal static bool TryGetName(IActivityExtension extension, out string? name)
    {
        try
        {
            name = extension.Name;
            return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            name = null;
            return false;
        }
    }

    // Calls that already failed on the design-time and validation paths, per extension instance. Those
    // paths run again on every property read, so each failure is logged once rather than every time.
    private static readonly ConditionalWeakTable<IActivityExtension, HashSet<string>> _failuresLogged = new();

    /// <summary>
    /// Registered legacy design-time extensions that apply to the given activity. An extension whose
    /// <see cref="IActivityExtension.AppliesTo"/> check throws is treated as not applying, so one faulty
    /// extension cannot break the property grid or workflow validation (which reads properties through
    /// the design-time type descriptor).
    /// </summary>
    public static IEnumerable<IActivityExtension> ForActivity(Activity activity)
    {
        foreach (var ext in All)
        {
            bool applies;
            try
            {
                applies = ext.AppliesTo(activity);
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                LogFailureOnce(ext, nameof(IActivityExtension.AppliesTo), ex, "it is skipped for that activity");
                applies = false;
            }

            if (applies)
            {
                yield return ext;
            }
        }
    }

    /// <summary>
    /// Logs a failed call into an extension outside the dispatcher (property grid, workflow validation)
    /// the first time it happens for that extension and call, and never again in this process.
    /// </summary>
    internal static void LogFailureOnce(IActivityExtension extension, string call, Exception exception, string consequence)
    {
        lock (_gate)
        {
            if (!_failuresLogged.GetOrCreateValue(extension).Add(call))
            {
                return;
            }
        }

        RunHealth.Warn("SUPER-D005",
            $"extension {extension.GetType().FullName} threw {exception.GetType().FullName} in {call}; {consequence}. Further {call} failures of this extension are not logged.",
            System.Diagnostics.TraceEventType.Warning);
    }
}
