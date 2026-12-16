using System.Activities;
using System.Runtime.CompilerServices;

namespace Super.Extensions;

/// <summary>
/// Central registry and entry point for the extension framework. Plugins register an
/// <see cref="IActivityExtension"/> here; design-time and runtime wiring live in the partial files.
/// </summary>
public static partial class SuperExtensions
{
    private static readonly List<IActivityExtension> _extensions = new();
    private static readonly object _gate = new();

    public static void Register(IActivityExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        lock (_gate)
        {
            if (_extensions.Any(e => e.Name == extension.Name))
            {
                throw new InvalidOperationException($"An extension named '{extension.Name}' is already registered.");
            }
            _extensions.Add(extension);
        }
    }

    public static void Clear()
    {
        lock (_gate)
        {
            _extensions.Clear();
        }
    }

    public static IReadOnlyList<IActivityExtension> All
    {
        get
        {
            lock (_gate)
            {
                return _extensions.ToArray();
            }
        }
    }

    // Calls that already failed on the design-time and validation paths, per extension instance. Those
    // paths run again on every property read, so each failure is logged once rather than every time.
    private static readonly ConditionalWeakTable<IActivityExtension, HashSet<string>> _failuresLogged = new();

    /// <summary>
    /// Registered extensions that apply to the given activity. An extension whose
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

        SuperRuntime.Log(
            $"extension {extension.GetType().FullName} threw {exception.GetType().FullName} in {call}; {consequence}. Further {call} failures of this extension are not logged.",
            System.Diagnostics.TraceEventType.Warning);
    }
}
