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
    private static int _generation;

    /// <summary>Changes whenever the registry is cleared, so discovery knows to scan everything again.</summary>
    internal static int Generation => Volatile.Read(ref _generation);

    /// <summary>Whether this very instance is registered.</summary>
    internal static bool IsRegistered(IActivityExtension extension)
    {
        lock (_gate)
        {
            return _extensions.Any(e => ReferenceEquals(e, extension));
        }
    }

    /// <summary>Whether an instance of exactly this type is registered.</summary>
    internal static bool IsTypeRegistered(Type type)
    {
        lock (_gate)
        {
            return _extensions.Any(e => e.GetType() == type);
        }
    }

    /// <summary>
    /// The registered extension with this name, if any. One whose <see cref="IActivityExtension.Name"/> throws
    /// can't be matched; that is logged once. Names are read outside the registry lock, as they are extension code.
    /// </summary>
    internal static IActivityExtension? FindByName(string name)
    {
        foreach (var extension in All)
        {
            try
            {
                if (string.Equals(extension.Name, name, StringComparison.Ordinal))
                {
                    return extension;
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                LogFailureOnce(extension, nameof(IActivityExtension.Name), ex, "it can't be matched against discovered extensions");
            }
        }
        return null;
    }

    public static void Register(IActivityExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        string name = extension.Name;
        lock (_gate)
        {
            // An extension already registered whose Name now throws must not block registering others.
            if (_extensions.Any(e => TryGetName(e, out var existing) && existing == name))
            {
                throw new InvalidOperationException($"An extension named '{name}' is already registered.");
            }
            _extensions.Add(extension);
        }
    }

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

    public static void Clear()
    {
        lock (_gate)
        {
            _extensions.Clear();
            Interlocked.Increment(ref _generation);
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
