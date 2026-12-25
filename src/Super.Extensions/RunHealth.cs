using System.Diagnostics;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>One set of diagnostics across binding retries. A reload has its own workflow services.</summary>
internal sealed class RunHealth
{
    private WeakReference<ExtensionDispatchTrackingParticipant>? _dispatcher;
    private SuperAttachStatus? _attach;
    private int _started, _finished, _levelFailed, _spanWarning, _metricWarning;
    private long _unmapped;
    private readonly Dictionary<string, int> _warnings = new(StringComparer.Ordinal);

    internal SinkDiagnostics Sinks { get; } = new();

    internal void Observe(ExtensionDispatchTrackingParticipant dispatcher) => _dispatcher = new(dispatcher);

    internal void Unmapped()
    {
        if (Interlocked.Increment(ref _unmapped) == 1 && DiagnosticLog.VerboseEnabled)
            DiagnosticLog.Write(RuntimeScope.Host, "SUPER-D010",
                "Activity outside the tracked definition tree. Further misses are counted.", TraceEventType.Verbose);
    }

    // Load Configuration replaces the settings, which then read the capture level again. A host can also read it
    // before the Robot's log is available, and that log needs the warning too.
    internal bool FirstLevelFailure(IExecutorRuntime? runtime)
    {
        int log = runtime == null ? 1 : 2;
        return (Interlocked.Or(ref _levelFailed, log) & log) == 0;
    }

    // A run without a destination and a wrong value have different remedies.
    internal bool FirstMetricWarning(bool noDestination)
    {
        int reason = noDestination ? 1 : 2;
        return (Interlocked.Or(ref _metricWarning, reason) & reason) == 0;
    }

    internal bool FirstSpanWarning() => Interlocked.Exchange(ref _spanWarning, 1) == 0;

    internal bool Allow(string code)
    {
        if (!DiagnosticLog.IsCode(code)) return false;
        lock (_warnings)
        {
            int count = _warnings.GetValueOrDefault(code);
            if (count >= 3) return false;
            _warnings[code] = count + 1;
            return true;
        }
    }

    internal static void Warn(string code, string message, TraceEventType level = TraceEventType.Warning)
    {
        if (level == TraceEventType.Verbose && !DiagnosticLog.VerboseEnabled) return;
        if (RuntimeScope.Settings is RunConfiguration run && !run.Health.Allow(code)) return;
        DiagnosticLog.Write(RuntimeScope.Host, code, message, level);
    }

    // Policy readers can run outside dispatch. Each retry may replace the reader,
    // but the workflow's budget must survive until the activation ends.
    internal static void WarnPolicy(IActivitiesSettingsReader? reader, IExecutorRuntime? runtime, string message)
    {
        const string code = "SUPER-D013";
        if (reader is RunConfiguration run)
        {
            if (!run.Health.Allow(code)) return;
            runtime = run.Runtime ?? runtime;
        }
        DiagnosticLog.Write(runtime, code, message, TraceEventType.Warning);
    }

    private ExtensionDispatchTrackingParticipant? Dispatcher =>
        _dispatcher != null && _dispatcher.TryGetTarget(out var value) ? value : null;

    internal SuperStatus Snapshot(RunConfiguration? settings)
    {
        var dispatcher = Dispatcher;
        var registry = dispatcher?.Extensions;
        var failures = dispatcher?.Failures;
        var central = settings?.LoadedPolicy;
        return new SuperStatus
        {
            Attach = _attach,
            ConfigurationFailed = settings?.Failed == true,
            Extensions = registry == null ? Array.Empty<string>() :
                Array.AsReadOnly(registry.Select(Implementation).ToArray()),
            Sinks = Sinks.Snapshot(),
            ConfigurationSources = settings?.Sources() ?? Array.Empty<string>(),
            RedactionPolicyId = dispatcher?.ActivePolicyId,
            PolicyId = central?.Rules?.Stamp.Id,
            PolicyVersion = central?.Rules?.Stamp.Version,
            PolicySha256 = central?.Rules?.Stamp.Sha256,
            PolicyProblem = central?.Reason,
            DisabledExtensions = registry == null ? Array.Empty<string>() :
                Array.AsReadOnly(registry.Where(failures!.IsDisabled).Select(Implementation).ToArray()),
            ExtensionErrors = failures?.Snapshot().Sum(e => (long)e.Failures) ?? 0,
            DispatcherErrors = failures?.DispatcherFailures ?? 0,
            UnmappedActivities = Interlocked.Read(ref _unmapped),
            Volume = dispatcher?.VolumeSnapshot() ?? new(),
        };
    }

    private static string Implementation(IActivityExtension extension)
    {
        var type = ExtensionDiscovery.ImplementationType(extension);
        return type.FullName ?? type.Name;
    }

    private static string Describe(IActivityExtension extension)
    {
        try { return ExtensionDiscovery.Describe(extension); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return Implementation(extension); }
    }

    private static string Names(IEnumerable<string> names)
    {
        var text = string.Join(",", names);
        return text.Length == 0 ? "none" : text;
    }

    internal void Start(SuperAttachStatus attach, IExecutorRuntime? runtime, RunConfiguration? settings,
        string binding = "initial", string? failure = null, bool configurationError = false, bool initialization = true)
    {
        // The existing status API has a detailed Reason. Keep exception text out of
        // typed snapshots and EventSource, including on an unsuccessful first attempt.
        var prior = _attach;
        if (initialization) _attach = attach with { Reason = null };
        if (attach.State == SuperAttachState.Attached && prior?.State != SuperAttachState.Attached &&
            Dispatcher is { } dispatcher)
        {
            using var scope = new RuntimeScope(runtime, settings);
            foreach (var instance in dispatcher.Extensions)
            {
                if (ExtensionDiscovery.Unwrap(instance) is not ISinkExtension extension) continue;
                try
                {
                    if (extension.SinkName is { } name && SinkOptions.ValidName(name))
                        Sinks.Register(name);
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
                {
                    Warn("SUPER-D014", "Could not read the public sink name.");
                }
            }
        }

        string code = attach.State switch
        {
            SuperAttachState.Disabled => "SUPER-D018",
            SuperAttachState.Failed => configurationError ? "SUPER-D004" : "SUPER-D003",
            _ => attach.Path == SuperAttachPath.Reflection ? "SUPER-D002" : "SUPER-D001"
        };
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            if (failure != null && Allow(code))
                DiagnosticLog.Write(runtime, code, settings?.Scrub(failure) ?? failure, TraceEventType.Warning);
            else if (prior?.State == SuperAttachState.Failed && attach.State == SuperAttachState.Attached)
                DiagnosticLog.Write(runtime, "SUPER-D001", $"Super recovered after retry. path={attach.Path}",
                    TraceEventType.Information, "Super recovered after retry.");
            return;
        }

        // Always write the startup line, counting a failed first attempt against
        // the same code as its retries and any later resolver failures.
        if (failure != null) Allow(code);
        var status = Snapshot(settings);
        string policy = status.RedactionPolicyId ?? "none";
        if (policy != RedactionSettings.Default.Id) policy = settings?.Scrub(policy) ?? policy;
        var fields = $"path={attach.Path?.ToString() ?? "unknown"} binding={binding} status={attach.State} " +
            $"sinks={Names(status.Sinks.Select(s => settings?.Scrub(s.Name) ?? s.Name))} " +
            $"sources={Names(status.ConfigurationSources)} redactionId={policy}";
        if (status.PolicyId != null) fields += $" policy={status.PolicyId}/{status.PolicyVersion} policySha256={status.PolicySha256}";
        if (status.PolicyProblem != null) fields += $" policyProblem={status.PolicyProblem}";
        if (attach.State == SuperAttachState.Attached)
        {
            string inventory = Dispatcher?.Extensions is { Count: > 0 } registry
                ? string.Join(", ", registry.Select(Describe)) : "none";
            fields += $" extension inventory: {inventory}";
        }
        var message = attach.State switch
        {
            SuperAttachState.Attached => $"Super attached on {status.RuntimeFingerprint}.",
            SuperAttachState.Disabled => $"Super disabled by SUPER_DISABLED ({settings?.DisabledBy}). Tracking skipped. {status.RuntimeFingerprint}.",
            _ => failure == null ? $"Super startup failed on {status.RuntimeFingerprint}."
                : settings?.Scrub(failure) is { } safe && safe != failure
                    ? $"Super startup failed on {status.RuntimeFingerprint}. {safe}" : failure
        };
        // Process-wide listeners receive only public runtime data, enum names and counts.
        string fallback = $"Super startup {status.RuntimeFingerprint}. status={attach.State} path={attach.Path} " +
            $"binding={binding} extensions={status.Extensions.Count} sinks={status.Sinks.Count} " +
            $"sources={Names(status.ConfigurationSources)}";
        var line = $"{message} {fields}";
        DiagnosticLog.WriteHealth(runtime, code, line,
            failure != null ? TraceEventType.Warning : TraceEventType.Information, fallback);
        if (DiagnosticLog.VerboseEnabled && attach.State != SuperAttachState.Disabled)
            DiagnosticLog.Write(runtime, "SUPER-D017", $"Super diagnostics enabled. binding={binding} " +
                $"captureArguments={Dispatcher?.CapturesArguments == true} threshold={Dispatcher?.Failures.Threshold ?? 0}",
                TraceEventType.Verbose, "Super diagnostics enabled.");
    }

    internal void Finish(RunConfiguration? settings, bool fromDispatcher = false)
    {
        if (_attach == null) FinishStandalone(settings);
        if (_attach == null || _attach.State == SuperAttachState.Disabled ||
            (!fromDispatcher && Dispatcher != null) || Interlocked.Exchange(ref _finished, 1) != 0) return;

        var status = Snapshot(settings);
        var volume = status.Volume;
        string counts = $"selected={volume.Selected} filtered={volume.Filtered} sampledOut={volume.SampledOut} " +
            $"limited={volume.Limited} overflowDropped={volume.OverflowDropped} discarded={volume.Discarded} " +
            $"extensionErrors={status.ExtensionErrors} dispatcherErrors={status.DispatcherErrors} unmapped={status.UnmappedActivities}";
        var sinks = Names(status.Sinks.Select(s => $"{settings?.Scrub(s.Name) ?? s.Name}(accepted={s.Accepted} exported={s.Exported} " +
            $"dropped={s.Dropped} failed={s.Failed} pending={s.Pending}" +
            (s.Truncated > 0 ? $" truncated={s.Truncated})" : ")")));
        long errors = status.Sinks.Sum(s => s.Failed);
        long drops = status.Sinks.Sum(s => s.Dropped);
        long truncated = status.Sinks.Sum(s => s.Truncated);
        string code = errors > 0 ? "SUPER-D009" : drops > 0 ? "SUPER-D008" : "SUPER-D016";
        string text = $"Super run summary status={_attach.State} sinks={sinks} disabled={Names(status.DisabledExtensions)} " +
            $"configurationFailed={status.ConfigurationFailed} {counts}";
        DiagnosticLog.WriteHealth(settings?.Runtime, code, text,
            errors > 0 ? TraceEventType.Warning : TraceEventType.Information,
            $"Super run summary status={_attach.State} sinks={status.Sinks.Count} failed={errors} dropped={drops}" +
            (truncated > 0 ? $" truncated={truncated}" : "") +
            $" disabled={status.DisabledExtensions.Count} {counts}");
    }

    // A workflow whose activities send without Super Initialize has no summary line.
    private void FinishStandalone(RunConfiguration? settings)
    {
        var shortened = Sinks.Snapshot().Where(static sink => sink.Truncated > 0).ToArray();
        if (shortened.Length == 0 || Interlocked.Exchange(ref _finished, 1) != 0) return;
        DiagnosticLog.WriteHealth(settings?.Runtime, "SUPER-D031", "Some names or values were too long and arrived shortened. " +
            Names(shortened.Select(sink => $"{settings?.Scrub(sink.Name) ?? sink.Name}(truncated={sink.Truncated})")),
            TraceEventType.Information, $"Some names or values arrived shortened. truncated={shortened.Sum(static sink => sink.Truncated)}");
    }
}
