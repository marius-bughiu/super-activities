using System.Activities;
using System.ComponentModel;
using System.Data;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>Reads the counts of the current run without sending them or ending the run.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads what this run has done so far, such as activity counts, slowest activities, exceptions, transactions and delivery counters.")]
public sealed class GetRunSummary : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get Run Summary";
    internal const string JsonDescription = "Summary as one JSON document. Its counts are zero if no summary is available.";
    internal const string TableDescription = "The same data as a DataTable with the columns Section, Name, Value and Detail.";
    internal const string PartialDescription = "True while the run has not ended. A summary that a workflow reads is always partial.";
    internal const string AvailableDescription = "True if this run collects a summary. False without Super Initialize or if the summary is off.";

    /// <summary>Creates a Get Run Summary activity.</summary>
    public GetRunSummary() => DisplayName = DefaultDisplayName;

    /// <summary>Summary as one JSON document. Its counts are zero if no summary is available.</summary>
    [Description(JsonDescription)]
    public OutArgument<string>? Json { get; set; } = new();

    /// <summary>The same data as a DataTable with the columns Section, Name, Value and Detail.</summary>
    [Description(TableDescription)]
    public OutArgument<DataTable>? Table { get; set; } = new();

    /// <summary>True while the run has not ended. A summary that a workflow reads is always partial.</summary>
    [Description(PartialDescription)]
    public OutArgument<bool>? Partial { get; set; } = new();

    /// <summary>True if this run collects a summary. False without Super Initialize or if the summary is off.</summary>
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
        var report = RunSummaryExtension.Read(context);
        Json?.Set(context, report.ToJson());
        Table?.Set(context, report.ToTable());
        Partial?.Set(context, report.Partial);
        Available?.Set(context, report.Available);
    }
}
