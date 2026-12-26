using System.Activities;
using System.Activities.Tracking;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // Exact name, because the package is optional. tools/siem/packages.json pins it.
    private const string LogMessage = "UiPath.Core.Activities.LogMessage";
    private ILogSink[] _logSinks = [];
    private RunContext? _logOrigin;
    private long _logStart, _logWindow;
    private int _logs, _logsInWindow;
    private bool _logsLimited;

    private void SubscribeLogs(ExtensionRegistry registry) =>
        _logSinks = registry.OfType<ILogSink>().Where(static sink => sink.AcceptsLogs).ToArray();

    /// <summary>
    /// Pass on a message that the workflow logged. It is a record of its own, so sampling does not apply. The activity
    /// rules, the type and depth filters and the limits of the volume policy do.
    /// </summary>
    private void SendLog(ActivityStateRecord record, DateTime time, Activity activity, ActivitySettings settings,
        string name, SpanTree.Node? node)
    {
        var volume = Policy.Volume;
        var redaction = Policy.Redaction;
        // The text is an argument, so whatever hides arguments hides it.
        if (!settings.ShouldEmit(record.State) || HidesText(activity) ||
            !volume.Allows(LogMessage, ReferenceEquals(activity, _root), _definitionDepth, TimeSpan.MaxValue, faulted: false) ||
            !settings.AllowsArgument("Message", redaction.AllowListOnly) || redaction.ExcludeName("Message")) return;

        // See ReadArguments. The new record reads the arguments of the live instance.
        var arguments = new ActivityStateRecord(record.InstanceId, record.RecordNumber, record.Activity, record.State).Arguments;
        var severity = SeverityOf(arguments.TryGetValue("Level", out var level) ? level : null);
        var rank = severity == LogSeverity.Unspecified ? LogSeverity.Info : severity;
        var sinks = Array.FindAll(_logSinks, sink => !Skip(sink) && rank >= sink.MinimumSeverity);
        if (sinks.Length == 0 || !arguments.TryGetValue("Message", out var message) || message == null ||
            _logsLimited && !HasLogRoom(volume)) return;

        string? text;
        // As in RequestSpan, only a whole text shows a credential. The workflow logs an exception on purpose.
        using (new RuntimeScope(_runtime, _settings, dispatcher: this, protects: true, showsExceptions: true)) text = redaction.TryWrite(message);
        if (string.IsNullOrWhiteSpace(text) || LimitsLog(volume)) return;

        var run = ContextFor(record.InstanceId);
        var trace = run.Trace.Current(Recorded);
        var attributes = new List<KeyValuePair<string, object>>(4)
        {
            new(Names.ActivityId, record.Activity.Id),
            new(Names.ActivityInstanceId, record.Activity.InstanceId),
            new(Names.ActivityDisplayName, name),
        };
        if (run.WorkflowFileName is { } file) attributes.Add(new(Names.WorkflowFile, file));
        var item = new WorkflowLog(run, _spans?.Describe(run) ?? (_logOrigin ??= run),
            _spans?.CommitTo(node, Shown) ?? (Recorded || run.Trace.Parent != null ? trace.SpanId : null),
            time, severity, text, attributes);
        foreach (var sink in sinks)
        {
            try
            {
                sink.OnLog(item);
                Failures.RecordSuccess(sink, nameof(ILogSink.OnLog));
            }
            catch (Exception ex) { Failures.RecordFailure(sink, nameof(ILogSink.OnLog), name, ex, includeMessage: false); }
        }
    }

    private static LogSeverity SeverityOf(object? level) => (level as Enum)?.ToString() switch
    {
        "Trace" => LogSeverity.Trace,
        "Info" => LogSeverity.Info,
        "Warn" => LogSeverity.Warn,
        "Error" => LogSeverity.Error,
        "Fatal" => LogSeverity.Fatal,
        _ => LogSeverity.Unspecified,
    };

    // The numbers of the volume policy, counted apart from the activities. A loop that logs must not use up their room.
    private bool HasLogRoom(VolumePolicy volume)
    {
        long now = Environment.TickCount64;
        if (_logs == 0) _logStart = now;
        long window = (now - _logStart) / 60_000;
        if (window != _logWindow) (_logWindow, _logsInWindow) = (window, 0);
        return _logs < volume.PerJob && _logsInWindow < volume.PerMinute;
    }

    private bool LimitsLog(VolumePolicy volume)
    {
        if (HasLogRoom(volume))
        {
            _logs++;
            _logsInWindow++;
            return false;
        }
        if (!_logsLimited)
            RunHealth.Warn("SUPER-D057", $"This run logged more than {volume.PerJob} messages or {volume.PerMinute} in one minute. " +
                "Super does not send the messages above these limits of the volume policy. The Robot log has them.");
        return _logsLimited = true;
    }

    private void FinishLogs()
    {
        var sinks = _logSinks;
        _logSinks = [];
        foreach (var sink in sinks)
            if (Ready && !Skip(sink)) RequestFlush(sink, sink.FlushLogs);
    }
}
