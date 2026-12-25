using System.Activities;
using System.ComponentModel;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>
/// Sends new audit or job events from Orchestrator to the security destinations of this machine. An asset remembers how far
/// it got. It changes only after every destination has confirmed the events, so a stopped run leaves no gap.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Sends new audit or job events from Orchestrator to the security destinations of this machine and remembers its position in an asset.")]
public sealed class ForwardOrchestratorEvents : OrchestratorEventActivity
{
    private const string DefaultDisplayName = "Forward Orchestrator Events";
    private const int DefaultOverlap = 10, MaxOverlap = 1440;
    internal const string SourceDescription = "The events to forward. Use one step and one checkpoint asset for each source and folder.";
    internal const string JobFolderDescription = "Only for jobs: path, key or numeric ID of their folder. Subfolders are not included.";
    internal const string CheckpointDescription = "Name of an existing Text asset with the value {}. This step keeps its position there.";
    internal const string CheckpointFolderDescription = "Path, key or numeric ID of the folder with the checkpoint asset. Use a folder that only the forwarder can change.";
    internal const string CheckpointScopeDescription = "Robot scope for the checkpoint asset, if it differs from the scope of the events. Without it and with an Orchestrator URL, the application uses OR.Default.";
    internal const string StartDescription = "Where the first run begins. Empty means one day ago. A checkpoint takes precedence.";
    internal const string OverlapDescription = "Minutes of the last window to read again, from 1 to 1440. The default is 10. This finds records that Orchestrator stored late.";
    internal const string ForwardedDescription = "Number of new events that every destination has confirmed.";
    internal const string CompletedDescription = "True when all events up to the start of this step were sent and the checkpoint was saved. False if nothing can confirm events, if a destination failed, if another job used the same checkpoint or if the checkpoint is later than the time of the server.";

    /// <summary>Creates a Forward Orchestrator Events activity.</summary>
    public ForwardOrchestratorEvents() => DisplayName = DefaultDisplayName;

    /// <summary>The events to forward. Use one step and one checkpoint asset for each source and folder.</summary>
    [Description(SourceDescription)]
    public OrchestratorEventSource Source { get; set; }

    /// <summary>Only for jobs: path, key or numeric ID of their folder. Subfolders are not included.</summary>
    [Description(JobFolderDescription)]
    public InArgument<string>? FolderPath { get; set; } = new();

    /// <summary>Only for the organization audit of a standalone installation: the name or ID of the organization.</summary>
    [Description(OrganizationDescription)]
    public InArgument<string>? Organization { get; set; } = new();

    /// <summary>Name of an existing Text asset with the value {}. This step keeps its position there.</summary>
    [RequiredArgument]
    [Description(CheckpointDescription)]
    public InArgument<string> CheckpointAsset { get; set; } = new();

    /// <summary>Path, key or numeric ID of the folder with the checkpoint asset.</summary>
    [RequiredArgument]
    [Description(CheckpointFolderDescription)]
    public InArgument<string> CheckpointFolder { get; set; } = new();

    /// <summary>Robot scope for the checkpoint asset, if it differs from the scope of the events.</summary>
    [Description(CheckpointScopeDescription)]
    public InArgument<string>? CheckpointScope { get; set; } = new();

    /// <summary>Where the first run begins. Empty means one day ago.</summary>
    [Description(StartDescription)]
    public InArgument<DateTimeOffset>? Start { get; set; } = new();

    /// <summary>Minutes of the last window to read again, from 1 to 1440. Defaults to 10.</summary>
    [Description(OverlapDescription)]
    public InArgument<int>? OverlapMinutes { get; set; } = new(DefaultOverlap);

    /// <summary>Number of new events that every destination has confirmed.</summary>
    [Description(ForwardedDescription)]
    public OutArgument<int>? ForwardedCount { get; set; } = new();

    /// <summary>True when all events up to the start of this step were sent and the checkpoint was saved.</summary>
    [Description(CompletedDescription)]
    public OutArgument<bool>? Completed { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (!Enum.IsDefined(Source)) metadata.AddValidationError("Select a source.");
        if (Source == OrchestratorEventSource.Jobs && FolderPath?.Expression == null) metadata.AddValidationError("Select the folder with the jobs.");
    }

    private protected override Func<CancellationToken, Task<Action<AsyncCodeActivityContext>>> Prepare(AsyncCodeActivityContext context, CancellationToken cancellation)
    {
        int minutes = OverlapMinutes?.Expression == null ? DefaultOverlap : OverlapMinutes.Get(context);
        if (minutes is < 1 or > MaxOverlap) throw new ArgumentException($"'{DisplayName}' needs an overlap from 1 to {MaxOverlap} minutes.");
        string asset = Text(CheckpointAsset, context) ?? throw new ArgumentException($"'{DisplayName}' needs the name of a checkpoint asset.");
        var store = Folder(Text(CheckpointFolder, context), "with the checkpoint");
        var folder = Source == OrchestratorEventSource.Jobs ? Folder(Text(FolderPath, context), "with the jobs") : null;
        var (organization, start, map) = (Text(Organization, context), Time(Start, context), Mapper(context, Source));
        // Without a destination there is nothing to read. This is also the case while the operator has turned events off.
        if (SecurityEventForwarder.OpenDelivery(context) is not { } delivery)
            return _ => Task.FromResult(Finish(new(0, false, [("SUPER-D040", "No Orchestrator events were read. Put Super Initialize first, and turn on a " +
                "security destination that takes all events and confirms them.")])));
        var events = Connect(context, Source, cancellation);
        var checkpoint = ConnectStore(context, Text(CheckpointScope, context), cancellation);
        return async token =>
        {
            try
            {
                using var client = await events.ConfigureAwait(false);
                var storeClient = await checkpoint.ConfigureAwait(false);
                var list = Open(client, Source, folder, organization);
                string stream = OrchestratorRecords.Short(OrchestratorRecords.Digest(list.Address, Source.ToString(), folder?.Header ?? "", folder?.Value ?? ""));
                return Finish(await new OrchestratorForwarder(list, map(list), delivery, storeClient, store, asset, stream, start,
                    TimeSpan.FromMinutes(minutes)).RunAsync(token).ConfigureAwait(false));
            }
            finally
            {
                // It can still be connecting when the first connection fails.
                _ = checkpoint.ContinueWith(static task =>
                {
                    if (task.Exception == null && !task.IsCanceled) task.Result.Dispose();
                }, TaskScheduler.Default);
            }
        };
    }

    private Action<AsyncCodeActivityContext> Finish(OrchestratorForwarder.Result result) => context =>
    {
        foreach (var (code, message) in result.Warnings) SuperExtensions.LogDiagnostic(context, code, message);
        ForwardedCount?.Set(context, result.Count);
        Completed?.Set(context, result.Completed);
    };
}
