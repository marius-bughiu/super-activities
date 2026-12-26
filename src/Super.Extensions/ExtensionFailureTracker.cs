using System.Diagnostics;

namespace Super.Extensions;

/// <summary>
/// Failure accounting for one dispatcher, and therefore for one run. It counts failures per extension,
/// opens a circuit breaker when one kind of call into an extension (its <c>AppliesTo</c> check, or one of
/// its callbacks) fails <see cref="Threshold"/> times in a row (the extension then gets no more events in
/// this run) and rate-limits the warnings. An extension that throws a fatal exception (see
/// <see cref="ExceptionGuard"/>) is disabled at once. Each dispatcher creates its own tracker, so the next
/// job starts clean. These methods run inside <c>Track</c>, so none of them throws.
/// </summary>
internal sealed class ExtensionFailureTracker
{
    /// <summary>Consecutive failures after which an extension is disabled, unless configured otherwise.</summary>
    internal const int DefaultThreshold = 10;

    private const int MaxMessageLength = 300;

    private readonly object _gate = new();
    private readonly Dictionary<IActivityExtension, ExtensionState> _states = new(ReferenceEqualityComparer.Instance);
    private readonly Action<string, TraceEventType>? _log;
    private int _dispatcherFailures;
    private bool _dispatcherQuiet;

    // Lets the healthy path (no failure so far) skip the lock entirely.
    private volatile bool _anyFailures;

    /// <param name="threshold">Consecutive failures before an extension is disabled; values below 1 use the default.</param>
    /// <param name="log">Where warnings go; defaults to the Robot log through <see cref="RuntimeScope.Log"/>.</param>
    public ExtensionFailureTracker(int threshold = DefaultThreshold, Action<string, TraceEventType>? log = null)
    {
        Threshold = threshold;
        _log = log;
    }

    /// <summary>
    /// Consecutive failures of one kind of call after which an extension is disabled for the rest of the run.
    /// Super Initialize may change it once the run's settings are known; a change applies to later failures
    /// only, and never re-enables a disabled extension.
    /// </summary>
    public int Threshold
    {
        get => Volatile.Read(ref _threshold);
        internal set => Volatile.Write(ref _threshold, value > 0 ? value : DefaultThreshold);
    }

    private int _threshold;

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
        if (!_anyFailures)
        {
            return false;
        }

        lock (_gate)
        {
            return _states.TryGetValue(extension, out var state) && state.Disabled;
        }
    }

    /// <summary>
    /// Records a call into the extension that completed (an <c>AppliesTo</c> check counts whether it returned
    /// true or false), which ends the failure streak for that kind of call.
    /// </summary>
    public void RecordSuccess(IActivityExtension extension, string call)
    {
        if (!_anyFailures)
        {
            return;
        }

        lock (_gate)
        {
            if (_states.TryGetValue(extension, out var state))
            {
                state.Streaks.Remove(call);
            }
        }
    }

    /// <summary>
    /// Records a failed call into an extension. The first <see cref="Threshold"/> failures of each
    /// extension are logged; after that they are only counted. When one kind of call has failed
    /// <see cref="Threshold"/> times in a row, the extension is disabled and one more warning says so.
    /// </summary>
    public void RecordFailure(IActivityExtension extension, string call, string? activityName, Exception exception,
        bool includeMessage = true)
    {
        string? warning = null;
        string? disabledWarning = null;
        string name = SafeName(extension);
        string description = includeMessage ? Describe(exception) : exception.GetType().FullName ?? exception.GetType().Name;

        lock (_gate)
        {
            _anyFailures = true;
            if (!_states.TryGetValue(extension, out var state))
            {
                state = new ExtensionState(name);
                _states.Add(extension, state);
            }

            state.Failures++;
            int streak = state.Streaks.TryGetValue(call, out var previous) ? previous + 1 : 1;
            state.Streaks[call] = streak;
            bool fatal = ExceptionGuard.IsFatal(exception);
            int threshold = Threshold; // read once: the run's settings may change it while records arrive
            bool disableNow = !state.Disabled && (fatal || streak >= threshold);

            if (!state.Quiet)
            {
                state.LoggedFailures++;
                warning = $"extension '{name}' threw {description} in {call} for activity '{activityName}'.";
                if (state.LoggedFailures >= threshold && !disableNow)
                {
                    state.Quiet = true;
                    warning += " Further failures of this extension in this run are counted but not logged.";
                }
            }

            if (disableNow)
            {
                state.Disabled = true;
                disabledWarning = fatal
                    ? $"extension '{name}' threw {exception.GetType().FullName} in {call} and is disabled for the rest of this run. Other extensions are not affected."
                    : $"extension '{name}' failed in {call} {streak} times in a row and is disabled for the rest of this run. Other extensions are not affected.";
            }
        }

        Emit(warning, "SUPER-D005");
        Emit(disabledWarning, "SUPER-D006");
    }

    /// <summary>
    /// Records a failure of the dispatcher itself. The first <see cref="Threshold"/> are logged; the
    /// workflow always continues.
    /// </summary>
    public void RecordDispatcherFailure(string stage, Exception exception)
    {
        string? warning = null;
        string description = Describe(exception);

        lock (_gate)
        {
            _dispatcherFailures++;
            if (!_dispatcherQuiet)
            {
                warning = $"dispatcher error in {stage}: {description}. The workflow continues.";
                if (_dispatcherFailures >= Threshold)
                {
                    _dispatcherQuiet = true;
                    warning += " Further dispatcher errors in this run are counted but not logged.";
                }
            }
        }

        Emit(warning, "SUPER-D007");
    }

    /// <summary>Failure counts and breaker state of every extension that has failed in this run.</summary>
    public IReadOnlyList<ExtensionHealth> Snapshot()
    {
        lock (_gate)
        {
            return _states.Values
                .Select(s => new ExtensionHealth(s.Name, s.Failures, s.Streaks.Values.DefaultIfEmpty(0).Max(), s.Disabled))
                .ToArray();
        }
    }

    private void Emit(string? warning, string code)
    {
        if (warning is null)
        {
            return;
        }

        try
        {
            if (_log == null) DiagnosticLog.Write(RuntimeScope.Host, code, warning, TraceEventType.Warning);
            else _log($"{warning} [{code}]", TraceEventType.Warning);
        }
        catch
        {
            // Diagnostics must never break a workflow.
        }
    }

    private static string SafeName(IActivityExtension extension)
    {
        try
        {
            return extension.Name;
        }
        catch
        {
            return extension.GetType().FullName ?? extension.GetType().Name;
        }
    }

    /// <summary>Exception type and message. <see cref="Exception.Message"/> is virtual and may itself throw.</summary>
    private static string Describe(Exception exception)
    {
        string type = exception.GetType().FullName ?? exception.GetType().Name;
        string message;
        try
        {
            message = exception.Message ?? string.Empty;
        }
        catch
        {
            message = "(message unavailable)";
        }

        // Check the whole message before a length limit can split a credential.
        if (RuntimeScope.Settings is RunConfiguration configuration)
            message = configuration.Scrub(message, credentialsOnly: false);
        message = ValueRedaction.FromSettings(RuntimeScope.Settings).Redact(message) ?? ValueRedaction.RedactedValue;
        if (message.Length > MaxMessageLength)
        {
            message = message[..MaxMessageLength] + "...";
        }
        return message.Length == 0 ? type : $"{type} ({message})";
    }

    private sealed class ExtensionState
    {
        public ExtensionState(string name) => Name = name;

        public string Name { get; }
        public int Failures { get; set; }
        public int LoggedFailures { get; set; }
        public bool Disabled { get; set; }

        /// <summary>Whether the notice that further failures are only counted was given.</summary>
        public bool Quiet { get; set; }

        /// <summary>Current failure streak per kind of call (AppliesTo, OnActivityStarted, OnActivityClosed).</summary>
        public Dictionary<string, int> Streaks { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>
/// Failure counts and circuit-breaker state of one extension in the current run.
/// <see cref="ConsecutiveFailures"/> is the longest current streak across its kinds of call.
/// </summary>
internal readonly record struct ExtensionHealth(string Name, int Failures, int ConsecutiveFailures, bool Disabled);
