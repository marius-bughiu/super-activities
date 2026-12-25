using System.Activities.Tracking;
using Super.Extensions;
using Super.Shared;

namespace Super.Governance.Activities;

/// <summary>The only counter of a run. It keeps numbers and names from the catalog, but no text of a workflow.</summary>
internal sealed class AiUsageCounter
{
    private const int MaxGroups = 10, MaxSteps = 64;
    private const string Other = "other";
    private const long RetryStoreAfterMs = 10_000;

    private readonly object _gate = new();
    private readonly AiUsageSettings _settings;
    private readonly AiTotals _part = new(), _pending = new();
    private readonly string? _earlier;
    private readonly Dictionary<(string Name, string Kind), (long Calls, TimeSpan Duration)> _groups = new();
    // Calls of listed steps that reported themselves and have not ended yet, and whether a report had a duration.
    private readonly Dictionary<string, bool> _reported = new(StringComparer.Ordinal);
    // Ended steps whose call nobody has described. An AI record that follows can belong to one of them.
    private readonly List<(string Instance, string Kind, string? Branch)> _undescribed = new();
    // Steps that stopped before a call, at a budget or a guardrail. A listed one ends without a call.
    private readonly HashSet<string> _stopped = new(StringComparer.Ordinal);
    private readonly bool _hasProcessBudget;
    private JobUsage _job = new();
    private bool _knowsJob;
    private AiTotals _process = new();
    private TimeSpan _duration;
    private ProcessUsage? _store;
    private long _storeRetryAt = long.MinValue, _sentAt = long.MinValue;
    private string? _storeProblem;
    private bool _processLost, _unsent;

    internal AiUsageCounter(AiUsageSettings settings, string? earlier)
    {
        _settings = settings;
        _earlier = earlier;
        _job.Continue(earlier);
        _hasProcessBudget = settings.Budgets.Keys.Any(static name => name.StartsWith(AiBudgets.Process, StringComparison.Ordinal));
    }

    /// <summary>Count a listed step that has ended.</summary>
    internal void Ended(ExtensionDispatchTrackingParticipant owner, ExtensionExecutionContext context, AiEntry entry)
    {
        var duration = context.Duration ?? TimeSpan.Zero;
        lock (_gate)
        {
            bool stopped = _stopped.Remove(context.InstanceId);
            // The step reported each of its calls. Only the unit cost of the step is new.
            if (_reported.Remove(context.InstanceId, out bool timed))
            {
                Count(owner, entry.Name, entry.Kind, 0, timed ? TimeSpan.Zero : duration, new Usage(Units: entry.Units));
                Pass(owner, context.Activity.Id);
            }
            else if (stopped) return;
            else
            {
                Count(owner, entry.Name, entry.Kind, 1, duration, new Usage(Units: entry.Units));
                string? branch = Pass(owner, context.Activity.Id);
                if (_undescribed.Count == MaxSteps) _undescribed.RemoveAt(0);
                _undescribed.Add((context.InstanceId, entry.Kind, branch));
            }
        }
        Observe(owner);
    }

    /// <summary>A listed step has ended and is no AI use, for example a request to another host.</summary>
    internal void Skipped(string instance)
    {
        lock (_gate)
        {
            _reported.Remove(instance);
            _stopped.Remove(instance);
        }
    }

    /// <summary>Steps that reported themselves and have not ended yet.</summary>
    internal int Waiting { get { lock (_gate) return _reported.Count; } }

    /// <summary>Count a call from an AI record, unless the counter has already seen the step that made it.</summary>
    internal void Reported(ExtensionDispatchTrackingParticipant owner, ActivityInfo step, AiCall call)
    {
        long input = Math.Max(0, call.InputTokens ?? 0), output = Math.Max(0, call.OutputTokens ?? 0);
        string type = step.TypeName is { } name ? name[..(name.IndexOf('[') is >= 0 and var end ? end : name.Length)] : Other;
        // Only a step that the extension follows ends here too. An entry of null or another connector means that it does not.
        bool listed = !call.OfEarlierStep && owner.DefinitionOf(step.Id) is { } definition && _settings.Catalog.Find(definition) != null;
        // A call that was stopped before it left has used nothing. A step can still make another one.
        if (call.Outcome == AiCallOutcome.Blocked && input == 0 && output == 0 && call.Cost is not > 0)
        {
            if (listed) lock (_gate) Stop(step.InstanceId);
            return;
        }
        var usage = new Usage(input, output, call.Cost, call.CostCurrency);
        var duration = call.Duration is { } elapsed && elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
        lock (_gate)
        {
            string? branch = owner.BranchOf(step.Id, out bool _);
            int seen = _undescribed.FindLastIndex(item => call.OfEarlierStep
                ? item.Branch == branch && Describes(call, item.Kind) : item.Instance == step.InstanceId);
            if (seen >= 0)
            {
                _undescribed.RemoveAt(seen);
                Count(owner, null, null, 0, TimeSpan.Zero, usage);
            }
            else
            {
                Count(owner, type, KindOf(call), 1, duration, usage);
                if (listed) _reported[step.InstanceId] = duration > TimeSpan.Zero || _reported.GetValueOrDefault(step.InstanceId);
                if (!call.OfEarlierStep) Pass(owner, step.Id);
            }
        }
        Observe(owner);
    }

    // Another AI step has made its call, so a record that follows describes that one. Without this, each step that
    // nobody described would hide a later call. The iterations of a Parallel For Each run at the same time.
    private string? Pass(ExtensionDispatchTrackingParticipant owner, string id)
    {
        string? branch = owner.BranchOf(id, out bool repeats);
        if (!repeats) _undescribed.RemoveAll(item => item.Branch == branch);
        return branch;
    }

    // If in doubt, the record is a call of its own. A count that is too low weakens the budget.
    private static bool Describes(AiCall call, string kind) => KindOf(call) is var described &&
        (described == kind || described == "model" && kind == "genai" || kind == "agent" && call.Agent != null);

    // The operation names come from the OpenTelemetry conventions for generative AI, except document.
    private static string KindOf(AiCall call) => call switch
    {
        { Operation: "document" } => "document",
        { Operation: "execute_tool" } or { McpMethod: not null } or { Tool: not null, Model: null } => "tool",
        { Operation: "invoke_agent" } or { Agent: not null, Model: null } => "agent",
        _ => "model"
    };

    private readonly record struct Usage(long Input = 0, long Output = 0, decimal? Cost = null, string? Currency = null,
        IReadOnlyDictionary<string, decimal>? Units = null);

    private void Count(ExtensionDispatchTrackingParticipant owner, string? name, string? kind, int calls, TimeSpan duration, Usage usage)
    {
        var used = new AiTotals();
        used.Add(calls, usage.Input, usage.Output, usage.Units);
        if (usage.Cost is { } cost) used.Spend(cost, usage.Currency);
        Job(owner).Add(used);
        _part.Add(used);
        _pending.Add(used);
        _duration += duration;
        _unsent = true;
        if (name == null || calls == 0 && duration == TimeSpan.Zero) return;
        var key = (name, kind!);
        if (!_groups.ContainsKey(key) && _groups.Count >= MaxGroups) key = (Other, Other);
        var group = _groups.GetValueOrDefault(key);
        _groups[key] = (group.Calls + calls, group.Duration + duration);
    }

    // A host can count steps before Super Initialize names the job. Take them along.
    private JobUsage Job(ExtensionDispatchTrackingParticipant owner)
    {
        if (_knowsJob || owner.CurrentRun?.JobId is not { } id) return _job;
        _knowsJob = true;
        var job = JobUsage.For(id);
        job.Continue(_earlier);
        job.Add(_part);
        return _job = job;
    }

    /// <summary>Throws if a budget has nothing left. The calls that run at the same time are not known yet.</summary>
    internal void Ensure(ExtensionDispatchTrackingParticipant owner, string? step)
    {
        if (_settings.Readable && _settings.Budgets.Count == 0) return;
        AiBudgetState? empty;
        bool announce;
        lock (_gate)
        {
            if (_settings.Readable) Synchronize(owner);
            empty = _settings.Readable ? Budgets(owner).FirstOrDefault(static budget => budget.UsedUp)
                : new(AiBudgetExceededException.Unreadable, 0, 0);
            if (empty == null) return;
            announce = IsNew(owner, empty);
            if (step != null) Stop(step);
        }
        if (announce) Announce(owner, empty, refused: true);
        throw new AiBudgetExceededException(empty.Name, empty.Limit, empty.Used);
    }

    private void Stop(string step)
    {
        // Most of these steps are not on the list, so nothing asks for them again.
        if (_stopped.Count == MaxSteps) _stopped.Clear();
        _stopped.Add(step);
    }

    // One report for each budget and job, and one for each day if the budget is renewed every day.
    private bool IsNew(ExtensionDispatchTrackingParticipant owner, AiBudgetState budget) => Job(owner).Report(
        budget.Name.StartsWith(AiBudgets.Process, StringComparison.Ordinal) ? FormattableString.Invariant($"{budget.Name} {DateTime.UtcNow:yyyyMMdd}") : budget.Name);

    // Super cannot stop an activity of UiPath. It says once for each budget that the job went beyond it.
    private void Observe(ExtensionDispatchTrackingParticipant owner)
    {
        AiBudgetState[] exceeded = [];
        bool send;
        lock (_gate)
        {
            if (_settings.Budgets.Count > 0)
            {
                Synchronize(owner);
                exceeded = Budgets(owner).Where(budget => budget.Used > budget.Limit && IsNew(owner, budget)).ToArray();
            }
            send = _sentAt == long.MinValue || Environment.TickCount64 - _sentAt >= _settings.Interval.TotalMilliseconds;
        }
        foreach (var budget in exceeded) Announce(owner, budget, refused: false);
        if (send) Send(owner, partial: true);
    }

    private static void Announce(ExtensionDispatchTrackingParticipant owner, AiBudgetState budget, bool refused)
    {
        // SUPER-D033 has already said that a budget cannot be read.
        if (budget.Name != AiBudgetExceededException.Unreadable) RunHealth.Warn("SUPER-D032", FormattableString.Invariant($"The AI budget {budget.Name} is used up: {budget.Used} of {budget.Limit}. ") +
            (refused ? "Super stopped the workflow before the next AI call." : "Super cannot stop activities of UiPath. Place Get AI Usage Summary before them."));
        if (owner.CurrentRun is not { } run) return;
        var record = new SecurityRecord(owner, run, DateTime.UtcNow, SecurityRecord.AiBudgetKind, "Reported");
        record.Budget(budget.Name, budget.Limit, budget.Used, refused);
        owner.OfferRunEvent(run, record);
    }

    private AiBudgetState[] Budgets(ExtensionDispatchTrackingParticipant owner) => _settings.Budgets.Select(item =>
    {
        bool job = item.Key.StartsWith(AiBudgets.Job, StringComparison.Ordinal);
        string measure = item.Key[(job ? AiBudgets.Job : AiBudgets.Process).Length..];
        decimal used = job ? Job(owner).Used(measure) : _process.Used(measure) + _pending.Used(measure);
        // Nobody knows what the other jobs have used, so nothing is left.
        return new AiBudgetState(item.Key, item.Value, !job && _processLost ? Math.Max(item.Value, used) : used);
    }).ToArray();

    // Add what this run used since the last time and read what all others used. If that fails, the calls stay
    // pending. The budget then sees this run and the last known total, or counts as used up if the file lost its total.
    private void Synchronize(ExtensionDispatchTrackingParticipant owner)
    {
        if (!_hasProcessBudget || Environment.TickCount64 < _storeRetryAt) return;
        string problem = "the process has no name";
        if (owner.CurrentRun is { ProcessName.Length: > 0 } run)
        {
            try
            {
                _process = (_store ??= new(_settings.Directory, run)).Add(_pending, DateTime.UtcNow, out bool damaged);
                _pending.Clear();
                _processLost = false;
                if (!damaged) return;
                problem = "a part of its file is damaged";
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                // The message can contain the path and the name of the account.
                _storeRetryAt = Environment.TickCount64 + RetryStoreAfterMs;
                _processLost |= ex is InvalidDataException;
                problem = $"its file cannot be used ({ex.GetType().Name})";
            }
        }
        if (_storeProblem == problem) return;
        _storeProblem = problem;
        RunHealth.Warn("SUPER-D034", (_processLost ? "The AI total of this process cannot be read, so its budget counts as used up"
            : "The AI total of this process may be too low") + $", because {problem}. The budget of the job is not affected.");
    }

    internal AiUsage Read(ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Synchronize(owner);
            return new()
            {
                Calls = _part.Calls, Duration = _duration, InputTokens = _part.Input, OutputTokens = _part.Output,
                Units = new SortedDictionary<string, decimal>(_part.Units, StringComparer.Ordinal),
                Cost = new SortedDictionary<string, decimal>(_part.Cost, StringComparer.Ordinal),
                Groups = _groups.OrderByDescending(static group => group.Value.Calls).ThenBy(static group => group.Key.Name, StringComparer.Ordinal)
                    .Select(static group => new AiUsageGroup(group.Key.Name, group.Key.Kind, group.Value.Calls, group.Value.Duration)).ToArray(),
                Budgets = Budgets(owner), BudgetReadable = _settings.Readable
            };
        }
    }

    /// <summary>The totals of the job and what was reported, for the part after a suspension.</summary>
    internal string? Save(ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate) return Job(owner).Save();
    }

    internal void Finish(ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            if (_part.IsEmpty) return;
            // The last record of a run says that it is complete, also if its numbers were already sent.
            _unsent = true;
        }
        Send(owner, partial: false);
        if (owner.CurrentRun is not { } run) return;
        // The destinations for security events take no other records. All other sinks have the usage record.
        var record = new SecurityRecord(owner, run, DateTime.UtcNow, SecurityRecord.AiUsageKind, "Reported");
        record.Usage(Read(owner));
        owner.OfferRunEvent(run, record, publish: false);
    }

    private void Send(ExtensionDispatchTrackingParticipant owner, bool partial)
    {
        lock (_gate)
        {
            if (!_unsent) return;
            _unsent = false;
            _sentAt = Environment.TickCount64;
        }
        if (owner.CurrentRun is { } run) owner.TryPublishRecord(AiUsageReport.Record(run, Read(owner), partial, owner));
    }
}
