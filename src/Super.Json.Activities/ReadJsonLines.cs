using System.Activities;
using System.Activities.Statements;
using System.ComponentModel;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>
/// Runs its body for each batch of records in a JSON Lines file. Only one batch is in memory and
/// the file is closed while the body runs.
/// </summary>
[DisplayName("Read JSON Lines")]
[Description("Reads a JSON Lines file in batches and runs the contained activities for each batch.")]
public sealed class ReadJsonLines : NativeActivity
{
    internal const string BodyDescription = "Activities for each batch. The argument records is an array of JTokens with one item per line.";
    internal const string FilePathDescription = "JSON Lines file in UTF-8, with one JSON value per line. Do not change it while the scope runs.";
    internal const string BatchSizeDescription = "Largest number of records per batch. Defaults to 1000. A batch also ends before 16 MiB of text.";
    internal const string RecordCountDescription = "Number of records in the batches that the body completed.";

    /// <summary>Creates a scope with an empty body and its records argument.</summary>
    public ReadJsonLines()
    {
        DisplayName = "Read JSON Lines";
        Body = new ActivityAction<JToken[]>
        {
            Argument = new DelegateInArgument<JToken[]>("records"),
            Handler = new Sequence { DisplayName = "Process records" }
        };
    }

    /// <summary>File to read.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Largest number of records per batch. Defaults to 1000.</summary>
    [Description(BatchSizeDescription)]
    public InArgument<int> BatchSize { get; set; } = 1000;

    /// <summary>Action that runs once per batch.</summary>
    [Description(BodyDescription)]
    public ActivityAction<JToken[]>? Body { get; set; }

    /// <summary>Records processed so far.</summary>
    [Description(RecordCountDescription)]
    public OutArgument<long> RecordCount { get; set; } = new();

    private readonly Variable<Run> _run = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler == null) metadata.AddValidationError("Read JSON Lines requires a Body action.");
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationVariable(_noPersist);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var path = FilePath.Get(context);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("FilePath is empty.", nameof(FilePath));
        var size = BatchSize.Get(context);
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(BatchSize), "BatchSize must be positive.");
        // The position is only valid for this file on this machine.
        _noPersist.Get(context).Enter(context);
        var run = new Run(new JsonLinesReader(path), size);
        _run.Set(context, run);
        RecordCount.Set(context, 0L);
        ReadNext(context, run);
    }

    private void ReadNext(NativeActivityContext context, Run run)
    {
        var records = run.Reader.Next(run.BatchSize);
        run.Pending = records.Length;
        if (records.Length > 0) context.ScheduleAction(Body, records, OnBatch);
    }

    private void OnBatch(NativeActivityContext context, ActivityInstance child)
    {
        // A body can still finish normally after a stop. Do not start another batch or report success.
        if (context.IsCancellationRequested)
        {
            context.MarkCanceled();
            return;
        }
        if (child.State != ActivityInstanceState.Closed) return;
        var run = _run.Get(context);
        RecordCount.Set(context, run.Count += run.Pending);
        ReadNext(context, run);
    }

    private sealed class Run(JsonLinesReader reader, int batchSize)
    {
        internal readonly JsonLinesReader Reader = reader;
        internal readonly int BatchSize = batchSize;
        internal int Pending;
        internal long Count;
    }
}
