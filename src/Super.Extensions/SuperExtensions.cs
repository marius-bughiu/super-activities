using System.Activities;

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

    // Extensions whose AppliesTo already threw here; each is logged once per process.
    private static readonly HashSet<string> _appliesToFailuresLogged = new(StringComparer.Ordinal);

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
                LogAppliesToFailureOnce(ext, ex);
                applies = false;
            }

            if (applies)
            {
                yield return ext;
            }
        }
    }

    private static void LogAppliesToFailureOnce(IActivityExtension extension, Exception exception)
    {
        string key = extension.GetType().AssemblyQualifiedName ?? extension.GetType().Name;
        lock (_gate)
        {
            if (!_appliesToFailuresLogged.Add(key))
            {
                return;
            }
        }

        SuperRuntime.Log(
            $"extension {extension.GetType().FullName} threw {exception.GetType().FullName} in AppliesTo; it is skipped for that activity. Further AppliesTo failures of this extension are not logged.",
            System.Diagnostics.TraceEventType.Warning);
    }
}
