using System.Activities.Tracking;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>
/// The counts of one run. A long loop adds nothing to it but numbers. Only the slowest activities, a few groups of
/// exceptions and the definitions of the workflow take memory. It never holds an argument or an exception.
/// </summary>
internal sealed class RunTotals(RunSummaryExtension source)
{
    internal const int MaxGroups = 10;

    internal struct Slow
    {
        internal string Name, Type, Instance, State;
        internal DateTime Start;
        internal TimeSpan Duration;
    }

    internal sealed class Group
    {
        internal string? Activity { get; set; }
        internal string? Message { get; set; }
        internal FaultKind Kind { get; init; }
        internal long Handled { get; set; }
        internal long Unhandled { get; set; }
    }

    private readonly object _gate = new();
    private readonly StepTracker _steps = new();
    private Slow[] _slowest = [];
    private readonly Dictionary<(string Type, string Source), Group> _groups = new();
    private readonly long[] _transactions = new long[Enum.GetValues<TransactionResult>().Length];
    private SummarySettings _settings = SummarySettings.Off;
    private RunContext? _binding;
    private long _executed, _closed, _faulted, _canceled, _notStarted, _retried, _hidden;
    private long _handled, _unhandled, _withheld, _other;
    private int _listed, _sensitiveValueCount;
    private bool _rootStarted;

    internal void Start(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(context.Run, owner);
            _executed++;
            if (context.IsRoot) _rootStarted = true;
            if (context.Settings.Level is ActivityTelemetryLevel.Off or ActivityTelemetryLevel.Summary) _hidden++;
            if (_steps.Start(context, owner, out _) == RetryAttempt.Repeated) _retried++;
        }
    }

    internal void End(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(context.Run, owner);
            if (_steps.End(context, owner, out var step) == RetryAttempt.Repeated) _retried++;
            // The runtime also reports activities that it scheduled and never ran.
            if (context.NeverRan)
            {
                _notStarted++;
                return;
            }
            if (context.State == ActivityStates.Closed) _closed++;
            else if (context.State == ActivityStates.Faulted) _faulted++;
            else _canceled++;

            if (context.State == ActivityStates.Closed) _transactions[(int)step.Transaction]++;
            if (step.Listed && context.Duration is { } duration && context.Settings.ShouldEmit(context.State))
                Rank(context, duration);
        }
    }

    private void Rank(ExtensionExecutionContext context, TimeSpan duration)
    {
        if (_slowest.Length == 0 || _listed == _slowest.Length && duration <= _slowest[^1].Duration) return;
        int place = _listed < _slowest.Length ? _listed++ : _listed - 1;
        for (; place > 0 && _slowest[place - 1].Duration < duration; place--) _slowest[place] = _slowest[place - 1];
        _slowest[place] = new()
        {
            Name = context.DisplayName, Type = context.TypeName, Instance = context.InstanceId, State = context.State,
            Start = context.EventTime - duration, Duration = duration
        };
    }

    internal void Fault(ActivityFaultEvent fault, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(fault.Run, owner);
            if (!_settings.Enabled) return;
            if (fault.Handled) _handled++;
            else _unhandled++;
            // Rules that hide an activity also hide which exception it threw.
            if (owner.FaultDefinition(fault.FaultSource.Id) == null)
            {
                _withheld++;
                return;
            }
            var key = (fault.Exception.TypeName, fault.FaultSource.Id);
            if (!_groups.TryGetValue(key, out var group))
            {
                if (_groups.Count == MaxGroups)
                {
                    _other++;
                    return;
                }
                _groups.Add(key, group = new() { Kind = fault.Kind });
            }
            group.Activity ??= fault.FaultSource.Name;
            if (_settings.Messages) group.Message ??= fault.Exception.Message;
            if (fault.Handled) group.Handled++;
            else group.Unhandled++;
        }
    }

    // Numbers survive a new binding of the run. Text was filtered by the rules of the old one.
    private void Protect(RunContext run, ExtensionDispatchTrackingParticipant owner)
    {
        int secrets = owner.Configuration?.SensitiveValueCount ?? 0;
        if (ReferenceEquals(_binding, run) && _sensitiveValueCount == secrets) return;
        bool rebound = _binding != null && !ReferenceEquals(_binding, run);
        if (!ReferenceEquals(_binding, run))
        {
            _settings = source.SettingsFor(owner);
            Array.Resize(ref _slowest, _settings.Slowest);
            _listed = Math.Min(_listed, _slowest.Length);
        }
        _binding = run;
        _sensitiveValueCount = secrets;
        // The report removes a new secret from whole texts. A shortened one can hold a part of it.
        for (int i = 0; i < _listed; i++)
            if (Discard(_slowest[i].Name)) _slowest[i].Name = ValueRedaction.RedactedValue;
        foreach (var group in _groups.Values)
        {
            if (Discard(group.Message)) group.Message = null;
            if (Discard(group.Activity)) group.Activity = ValueRedaction.RedactedValue;
        }

        bool Discard(string? text) => text != null && (rebound || ValueRedaction.OriginalLength(text) != null);
    }

    internal SummaryReport Report(RunContext run, ExtensionDispatchTrackingParticipant owner, SuperStatus status, RunEnd? end)
    {
        var usage = owner.ReadAiUsage();
        lock (_gate)
        {
            Protect(run, owner);
            var policy = owner.Policy.Redaction;
            string Safe(string? text) => (text == null ? null
                : policy.Redact(owner.Configuration?.Scrub(text, credentialsOnly: true) ?? text)) ?? ValueRedaction.RedactedValue;
            return new()
            {
                Available = true, Partial = end == null, Run = run, ProcessName = run.ProcessName is { } process ? Safe(process) : null,
                Segment = owner.Segment, Suspended = end?.Suspended == true, Outcome = end?.Outcome,
                Start = owner.FirstEvent, End = owner.LastEvent,
                // A resumed part never sees the start of the workflow.
                Gaps = owner.MissedRecords || owner.Segment == 1 && !_rootStarted,
                Executed = _executed, Closed = _closed, Faulted = _faulted, Canceled = _canceled, NotStarted = _notStarted,
                Retried = _retried, Hidden = _hidden,
                Slowest = _slowest.Take(_listed).Select(item => new SlowActivity(Safe(item.Name), Safe(item.Type),
                    item.Instance, item.State, item.Start, item.Duration)).ToArray(),
                FaultsObserved = owner.ObservesFaults, Handled = _handled, Unhandled = _unhandled,
                Undecided = owner.PendingFaults, Withheld = _withheld, OtherExceptions = _other,
                Exceptions = _groups.Select(pair => new ExceptionGroup(Safe(pair.Key.Type), pair.Value.Kind,
                    Safe(pair.Value.Activity), pair.Value.Handled, pair.Value.Unhandled,
                    pair.Value.Message is { } message ? Safe(message) : null))
                    .OrderByDescending(group => group.Handled + group.Unhandled).ToArray(),
                Successful = _transactions[(int)TransactionResult.Successful],
                FailedBusiness = _transactions[(int)TransactionResult.FailedBusiness],
                FailedApplication = _transactions[(int)TransactionResult.FailedApplication],
                UnknownTransactions = _transactions[(int)TransactionResult.Unknown],
                AiUsage = usage,
                Status = status
            };
        }
    }
}
