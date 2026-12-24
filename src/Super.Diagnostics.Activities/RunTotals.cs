using System.Activities;
using System.Activities.Tracking;
using System.Runtime.CompilerServices;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>
/// The counts of one run. A long loop adds nothing to it but numbers. Only the slowest activities, a few groups of
/// exceptions and the definitions of the workflow take memory. It never holds an argument or an exception.
/// </summary>
internal sealed class RunTotals(SummarySettings settings)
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
    // Coded runs create definitions as they go and drop them again.
    private readonly ConditionalWeakTable<Activity, StepProfile> _steps = new();
    private readonly Slow[] _slowest = new Slow[settings.Slowest];
    private readonly Dictionary<(string Type, string Source), Group> _groups = new();
    private readonly long[] _transactions = new long[Enum.GetValues<TransactionResult>().Length];
    // Retry scopes that are open, and those that have not started their body yet.
    private Dictionary<Activity, (int Open, int Waiting)>? _retries;
    private Dictionary<Activity, Activity>? _bodies;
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
            var activity = context.Definition;
            if (_bodies?.TryGetValue(activity, out var scope) == true) Attempt(scope!);
            if (Profile(context, owner).RetryBody is not { } body) return;
            _retries ??= new(ReferenceEqualityComparer.Instance);
            var (open, waiting) = _retries.GetValueOrDefault(activity);
            _retries[activity] = (open + 1, waiting + 1);
            (_bodies ??= new(ReferenceEqualityComparer.Instance))[body] = activity;
        }
    }

    // The records do not tell which instance of a scope starts its body. The first start of each instance
    // is not a retry, so it is enough to count how many instances still wait for one.
    private void Attempt(Activity scope)
    {
        var (open, waiting) = _retries![scope];
        if (waiting == 0) _retried++;
        else _retries[scope] = (open, waiting - 1);
    }

    internal void End(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(context.Run, owner);
            // The runtime also reports activities that it scheduled and never ran.
            if (context.NeverRan)
            {
                _notStarted++;
                return;
            }
            if (context.State == ActivityStates.Closed) _closed++;
            else if (context.State == ActivityStates.Faulted) _faulted++;
            else _canceled++;

            var step = Profile(context, owner);
            if (step.RetryBody != null && _retries?.TryGetValue(context.Definition, out var scope) == true && scope.Open > 0)
                _retries[context.Definition] = (scope.Open - 1, Math.Min(scope.Waiting, scope.Open - 1));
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

    private StepProfile Profile(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        if (_steps.TryGetValue(context.Definition, out var step)) return step;
        step = StepProfile.Create(context.Definition, context.IsRoot, owner.IsInternal(context.DefinitionId));
        _steps.Add(context.Definition, step);
        return step;
    }

    internal void Fault(ActivityFaultEvent fault, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(fault.Run, owner);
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
            if (settings.Messages) group.Message ??= fault.Exception.Message;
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
        _binding = run;
        _sensitiveValueCount = secrets;
        // The report removes a new secret from whole names. A shortened text can hold a part of it.
        int limit = owner.Policy.Redaction.MaxLength;
        for (int i = 0; i < _listed; i++)
            if (rebound || _slowest[i].Name.Length >= limit) _slowest[i].Name = ValueRedaction.RedactedValue;
        foreach (var group in _groups.Values)
        {
            group.Message = null;
            if (rebound || group.Activity?.Length >= limit) group.Activity = ValueRedaction.RedactedValue;
        }
    }

    internal SummaryReport Report(RunContext run, ExtensionDispatchTrackingParticipant owner, SuperStatus status, RunEnd? end)
    {
        lock (_gate)
        {
            Protect(run, owner);
            var policy = owner.Policy.Redaction;
            string Safe(string? text) =>
                text == null ? ValueRedaction.RedactedValue : owner.Configuration?.Scrub(text, credentialsOnly: true) ?? text;
            string Type(string name) => Safe(policy.Redact(name));
            return new()
            {
                Available = true, Partial = end == null, Run = run, ProcessName = run.ProcessName is { } process ? Safe(process) : null,
                Segment = owner.Segment, Suspended = end?.Suspended == true, Outcome = end?.Outcome,
                Start = owner.FirstEvent, End = owner.LastEvent,
                // A resumed part never sees the start of the workflow.
                Gaps = owner.MissedRecords || owner.Segment == 1 && !_rootStarted,
                Executed = _executed, Closed = _closed, Faulted = _faulted, Canceled = _canceled, NotStarted = _notStarted,
                Retried = _retried, Hidden = _hidden,
                Slowest = _slowest.Take(_listed).Select(item => new SlowActivity(Safe(item.Name), Type(item.Type),
                    item.Instance, item.State, item.Start, item.Duration)).ToArray(),
                FaultsObserved = owner.ObservesFaults, Handled = _handled, Unhandled = _unhandled,
                Undecided = owner.PendingFaults, Withheld = _withheld, OtherExceptions = _other,
                Exceptions = _groups.Select(pair => new ExceptionGroup(Type(pair.Key.Type), pair.Value.Kind,
                    Safe(pair.Value.Activity), pair.Value.Handled, pair.Value.Unhandled,
                    pair.Value.Message is { } message ? Safe(message) : null))
                    .OrderByDescending(group => group.Handled + group.Unhandled).ToArray(),
                Successful = _transactions[(int)TransactionResult.Successful],
                FailedBusiness = _transactions[(int)TransactionResult.FailedBusiness],
                FailedApplication = _transactions[(int)TransactionResult.FailedApplication],
                UnknownTransactions = _transactions[(int)TransactionResult.Unknown],
                Status = status
            };
        }
    }
}
