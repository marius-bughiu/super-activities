using System.Diagnostics;

namespace Super.Extensions;

/// <summary>
/// Failure accounting for one dispatcher, and therefore for one run. It counts failures per extension,
/// opens a circuit breaker after <see cref="Threshold"/> consecutive failures (the extension then gets no
/// more events in this run) and rate-limits the warnings. Each dispatcher creates its own tracker, so
/// the next job starts clean.
/// </summary>
internal sealed class ExtensionFailureTracker
{
    /// <summary>Consecutive failures after which an extension is disabled, unless configured otherwise.</summary>
    internal const int DefaultThreshold = 10;

    private const int MaxMessageLength = 300;

    private readonly object _gate = new();
    private readonly Dictionary<IActivityExtension, ExtensionState> _states = new(ReferenceEqualityComparer.Instance);
    private readonly Action<string, TraceEventType> _log;
    private int _dispatcherFailures;

    /// <param name="threshold">Consecutive failures before an extension is disabled; values below 1 use the default.</param>
    /// <param name="log">Where warnings go; defaults to the Robot log through <see cref="SuperRuntime.Log"/>.</param>
    public ExtensionFailureTracker(int threshold = DefaultThreshold, Action<string, TraceEventType>? log = null)
    {
        Threshold = threshold > 0 ? threshold : DefaultThreshold;
        _log = log ?? SuperRuntime.Log;
    }

    /// <summary>Consecutive failures after which an extension is disabled for the rest of the run.</summary>
    public int Threshold { get; }

    /// <summary>Failures of the dispatcher itself (for example while mapping activities), outside any extension.</summary>
    public int DispatcherFailures
    {
        get
        {
            lock (_gate)
            {
                return _dispatcherFailures;
            }
        }
    }

    /// <summary>True once the extension's circuit breaker has opened in this run.</summary>
    public bool IsDisabled(IActivityExtension extension)
    {
        lock (_gate)
        {
            return _states.TryGetValue(extension, out var state) && state.Disabled;
        }
    }

    /// <summary>Records a callback that completed, which resets the extension's consecutive-failure count.</summary>
    public void RecordSuccess(IActivityExtension extension)
    {
        lock (_gate)
        {
            if (_states.TryGetValue(extension, out var state))
            {
                state.ConsecutiveFailures = 0;
            }
        }
    }

    /// <summary>
    /// Records a failed call into an extension. The first <see cref="Threshold"/> failures of each
    /// extension are logged; after that they are only counted. When the consecutive count reaches the
    /// threshold the extension is disabled and one more warning says so.
    /// </summary>
    public void RecordFailure(IActivityExtension extension, string callback, string? activityName, Exception exception)
    {
        string? warning = null;
        string? disabledWarning = null;
        string name = SafeName(extension);

        lock (_gate)
        {
            if (!_states.TryGetValue(extension, out var state))
            {
                state = new ExtensionState(name);
                _states.Add(extension, state);
            }

            state.Failures++;
            state.ConsecutiveFailures++;
            bool disableNow = !state.Disabled && state.ConsecutiveFailures >= Threshold;

            if (state.LoggedFailures < Threshold)
            {
                state.LoggedFailures++;
                warning = $"extension '{name}' threw {exception.GetType().FullName} in {callback} for activity '{activityName}': {Truncate(exception.Message)}";
                if (state.LoggedFailures == Threshold && !disableNow)
                {
                    warning += " Further failures of this extension in this run are counted but not logged.";
                }
            }

            if (disableNow)
            {
                state.Disabled = true;
                disabledWarning = $"extension '{name}' failed {state.ConsecutiveFailures} times in a row and is disabled for the rest of this run. Other extensions are not affected.";
            }
        }

        if (warning is not null)
        {
            _log(warning, TraceEventType.Warning);
        }
        if (disabledWarning is not null)
        {
            _log(disabledWarning, TraceEventType.Warning);
        }
    }

    /// <summary>
    /// Records a failure of the dispatcher itself. The first <see cref="Threshold"/> are logged; the
    /// workflow always continues.
    /// </summary>
    public void RecordDispatcherFailure(string stage, Exception exception)
    {
        string? warning = null;
        lock (_gate)
        {
            _dispatcherFailures++;
            if (_dispatcherFailures <= Threshold)
            {
                warning = $"dispatcher error in {stage}: {exception.GetType().FullName}: {Truncate(exception.Message)} The workflow continues.";
                if (_dispatcherFailures == Threshold)
                {
                    warning += " Further dispatcher errors in this run are counted but not logged.";
                }
            }
        }

        if (warning is not null)
        {
            _log(warning, TraceEventType.Warning);
        }
    }

    /// <summary>Failure counts and breaker state of every extension that has failed in this run.</summary>
    public IReadOnlyList<ExtensionHealth> Snapshot()
    {
        lock (_gate)
        {
            return _states.Values
                .Select(s => new ExtensionHealth(s.Name, s.Failures, s.ConsecutiveFailures, s.Disabled))
                .ToArray();
        }
    }

    private static string SafeName(IActivityExtension extension)
    {
        try
        {
            return extension.Name;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return extension.GetType().FullName ?? "?";
        }
    }

    private static string Truncate(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }
        return message.Length <= MaxMessageLength ? message : message[..MaxMessageLength] + "...";
    }

    private sealed class ExtensionState
    {
        public ExtensionState(string name) => Name = name;

        public string Name { get; }
        public int Failures { get; set; }
        public int ConsecutiveFailures { get; set; }
        public int LoggedFailures { get; set; }
        public bool Disabled { get; set; }
    }
}

/// <summary>Failure counts and circuit-breaker state of one extension in the current run.</summary>
internal readonly record struct ExtensionHealth(string Name, int Failures, int ConsecutiveFailures, bool Disabled);
