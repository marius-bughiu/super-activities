using System.Activities.Tracking;
using System.Text.Json;
using Super.Shared;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

// Implemented by the companion Governance package, which owns the only counter of a run. Other packages report a
// call as an AI record, ask EnsureAiBudget before a call and read the counts through ReadAiUsage of the dispatcher.
internal interface IAiUsageSource : IActivityExtension
{
    /// <summary>Count a call that an activity or a workflow reported as an AI record.</summary>
    void Report(ExtensionDispatchTrackingParticipant owner, ActivityInfo step, AiCall call);

    /// <summary>Throws <see cref="AiBudgetExceededException"/> if a budget is used up.</summary>
    void EnsureBudget(ExtensionDispatchTrackingParticipant owner, string? step);

    /// <summary>The counts of this part of the run up to now.</summary>
    AiUsage Read(ExtensionDispatchTrackingParticipant owner);

    /// <summary>The totals of the job as text that a suspended workflow keeps. Null if there is nothing to keep.</summary>
    string? Save(ExtensionDispatchTrackingParticipant owner);

    /// <summary>The run has nothing more to count. Send what the sinks have not seen yet, and the totals as a security event.</summary>
    void Finish(ExtensionDispatchTrackingParticipant owner);
}

internal sealed record AiUsageGroup(string Name, string Kind, long Calls, TimeSpan Duration);

internal sealed record AiBudgetState(string Name, decimal Limit, decimal Used)
{
    /// <summary>The next call that asks is refused. Super learns the use of a call only when it has ended.</summary>
    internal bool UsedUp => Used >= Limit;
}

/// <summary>A finished copy of the counter. It holds no text of a workflow.</summary>
internal sealed record AiUsage
{
    /// <summary>Setting of the operator with the highest budget. The Governance package reads it.</summary>
    internal const string LimitKey = PolicySetting.BudgetLimit;
    internal const string Note = "Counted by Super. This is an estimate and not billing data.";

    internal long Calls { get; init; }
    internal TimeSpan Duration { get; init; }
    internal long InputTokens { get; init; }
    internal long OutputTokens { get; init; }
    /// <summary>Estimated consumption by UiPath's unit code. Plans charge one of them, so never add them up.</summary>
    internal IReadOnlyDictionary<string, decimal> Units { get; init; } = new Dictionary<string, decimal>();
    internal IReadOnlyDictionary<string, decimal> Cost { get; init; } = new Dictionary<string, decimal>();
    internal IReadOnlyList<AiUsageGroup> Groups { get; init; } = [];
    internal IReadOnlyList<AiBudgetState> Budgets { get; init; } = [];
    /// <summary>False if Super could not read a budget. Calls that ask are refused then.</summary>
    internal bool BudgetReadable { get; init; } = true;
    internal bool BudgetUsedUp => !BudgetReadable || Budgets.Any(static budget => budget.UsedUp);

    /// <summary>Write the object that the usage record, the run summary and Get AI Usage Summary share.</summary>
    internal void Write(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteString("note", Note);
        json.WriteNumber("calls", Calls);
        json.WriteNumber("durationMs", Duration.TotalMilliseconds);
        json.WriteNumber("inputTokens", InputTokens);
        json.WriteNumber("outputTokens", OutputTokens);
        Amounts("units", Units);
        Amounts("cost", Cost);
        json.WriteStartArray("groups");
        foreach (var group in Groups)
        {
            json.WriteStartObject();
            json.WriteString("name", group.Name);
            json.WriteString("kind", group.Kind);
            json.WriteNumber("calls", group.Calls);
            json.WriteNumber("durationMs", group.Duration.TotalMilliseconds);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteBoolean("budgetReadable", BudgetReadable);
        json.WriteStartArray("budgets");
        foreach (var budget in Budgets)
        {
            json.WriteStartObject();
            json.WriteString("name", budget.Name);
            json.WriteNumber("limit", budget.Limit);
            json.WriteNumber("used", budget.Used);
            json.WriteBoolean("usedUp", budget.UsedUp);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();

        void Amounts(string name, IReadOnlyDictionary<string, decimal> amounts)
        {
            json.WriteStartObject(name);
            foreach (var (code, amount) in amounts) json.WriteNumber(code, amount);
            json.WriteEndObject();
        }
    }

    /// <summary>For the job span, so that each sink of spans has the usage of a job without the text of a record.</summary>
    internal IEnumerable<KeyValuePair<string, object>> ToAttributes()
    {
        yield return new(Names.RunAiCalls, Calls);
        if (Budgets.Count > 0 || !BudgetReadable) yield return new(Names.RunAiBudgetUsedUp, BudgetUsedUp);
        if (Calls == 0) yield break;
        yield return new(Names.RunAiDurationMs, Duration.TotalMilliseconds);
        yield return new(Names.RunAiInputTokens, InputTokens);
        yield return new(Names.RunAiOutputTokens, OutputTokens);
        foreach (var (code, amount) in Units) yield return new(Names.RunAiUnitsPrefix + code.ToLowerInvariant(), (double)amount);
        foreach (var (code, amount) in Cost) yield return new(Names.RunAiCostPrefix + code.ToLowerInvariant(), (double)amount);
    }
}
