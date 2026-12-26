using System.Activities;
using System.ComponentModel;
using System.Data;
using Super.Extensions;

namespace Super.Governance.Activities;

/// <summary>
/// Reads the AI calls that Super counted in the current run. The numbers are estimates and not billing data. It can
/// also stop a workflow before the next AI step if a budget is used up.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads the AI calls, tokens and estimated units of this run. Estimates, not billing data. Can fail if a budget is used up.")]
public sealed class GetAiUsageSummary : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get AI Usage Summary";
    internal const string FailDescription = "Throws AiBudgetExceededException if a budget is used up. " +
        "Place the activity before an AI step of UiPath, which Super cannot stop itself.";
    internal const string JsonDescription = "Usage as one JSON document with calls, tokens, units, cost and budgets. Estimates, not billing data.";
    internal const string TableDescription = "The same data as a DataTable with the columns Section, Name, Value and Detail.";
    internal const string CallsDescription = "Number of AI calls that Super counted in this run.";
    internal const string UsedUpDescription = "True if a budget of the job or the process is used up or cannot be read. False without a budget.";
    internal const string AvailableDescription = "True if Super counts AI calls in this run. False without Super Initialize.";

    /// <summary>Creates a Get AI Usage Summary activity.</summary>
    public GetAiUsageSummary() => DisplayName = DefaultDisplayName;

    /// <summary>
    /// Throws <see cref="AiBudgetExceededException"/> if a budget is used up. Place the activity before an AI step of
    /// UiPath, which Super cannot stop itself.
    /// </summary>
    [Description(FailDescription)]
    [DefaultValue(false)]
    public bool FailIfBudgetUsedUp { get; set; }

    /// <summary>Usage as one JSON document with calls, tokens, units, cost and budgets. Estimates, not billing data.</summary>
    [Description(JsonDescription)]
    public OutArgument<string>? Json { get; set; } = new();

    /// <summary>The same data as a DataTable with the columns Section, Name, Value and Detail.</summary>
    [Description(TableDescription)]
    public OutArgument<DataTable>? Table { get; set; } = new();

    /// <summary>Number of AI calls that Super counted in this run.</summary>
    [Description(CallsDescription)]
    public OutArgument<long>? Calls { get; set; } = new();

    /// <summary>True if a budget of the job or the process is used up or cannot be read. False without a budget.</summary>
    [Description(UsedUpDescription)]
    public OutArgument<bool>? BudgetUsedUp { get; set; } = new();

    /// <summary>True if Super counts AI calls in this run. False without Super Initialize.</summary>
    [Description(AvailableDescription)]
    public OutArgument<bool>? Available { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        if (FailIfBudgetUsedUp) SuperExtensions.EnsureAiBudget(context);
        var usage = SuperExtensions.ReadAiUsage(context);
        var counts = usage ?? new();
        Json?.Set(context, AiUsageReport.ToJson(SuperExtensions.ContextForRun(context), context.WorkflowInstanceId, usage));
        Table?.Set(context, AiUsageReport.ToTable(counts));
        Calls?.Set(context, counts.Calls);
        BudgetUsedUp?.Set(context, counts.BudgetUsedUp);
        Available?.Set(context, usage != null);
    }
}
