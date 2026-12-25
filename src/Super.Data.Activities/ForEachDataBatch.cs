using System.Activities;
using System.Activities.Statements;
using System.ComponentModel;
using System.Data;

namespace Super.Data.Activities;

/// <summary>
/// Runs its body for each batch of rows in a Parquet or Avro file. Only one batch is in memory and
/// the file is closed while the body runs.
/// </summary>
[DisplayName("For Each Data Batch")]
[Description("Reads a Parquet or Avro file in batches and runs the contained activities for each batch.")]
public sealed class ForEachDataBatch : NativeActivity
{
    internal const string BodyDescription = "Activities for each batch. The argument batch is a DataTable with the rows.";
    internal const string FilePathDescription = "Parquet or Avro file to read. Do not change it while the scope runs.";
    internal const string BatchSizeDescription = "Largest number of rows per batch. Defaults to 10000. A batch also ends after 64 MiB of text and binary data or 100000000 values.";
    internal const string RowCountDescription = "Number of rows in the batches that the body completed.";

    /// <summary>Creates a scope with an empty body and its batch argument.</summary>
    public ForEachDataBatch()
    {
        DisplayName = "For Each Data Batch";
        _read = new(_run, _batch) { DisplayName = "Read batch" };
        Body = new ActivityAction<DataTable>
        {
            Argument = new DelegateInArgument<DataTable>("batch"),
            Handler = new Sequence { DisplayName = "Process batch" }
        };
    }

    /// <summary>Action that runs once per batch.</summary>
    [Description(BodyDescription)]
    public ActivityAction<DataTable>? Body { get; set; }

    /// <summary>File to read. Its first bytes decide about the format.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Largest number of rows per batch. Defaults to 10000.</summary>
    [Description(BatchSizeDescription)]
    public InArgument<int> BatchSize { get; set; } = 10_000;

    /// <summary>Names of the columns to read. Empty reads all columns.</summary>
    [Description(Input.ColumnsDescription)]
    public InArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <summary>Names of columns to return as exact text.</summary>
    [Description(Input.TextColumnsDescription)]
    public InArgument<IEnumerable<string>> TextColumns { get; set; } = new();

    /// <summary>Rows processed so far.</summary>
    [Description(RowCountDescription)]
    public OutArgument<long> RowCount { get; set; } = new();

    private readonly Variable<Run> _run = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly Variable<DataTable?> _batch = new();
    // Reading runs outside the workflow thread, so that a stop does not wait for a large batch.
    private readonly ReadBatch _read;

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler == null) metadata.AddValidationError("For Each Data Batch requires a Body action.");
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationVariable(_batch);
        metadata.AddImplementationChild(_read);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        int size = Input.Positive(BatchSize, context, nameof(BatchSize));
        // The position is only valid for this file on this machine.
        _noPersist.Get(context).Enter(context);
        _run.Set(context, new Run(path, size, Input.Names(Columns, context), Input.Names(TextColumns, context)));
        RowCount.Set(context, 0L);
        context.ScheduleActivity(_read, OnRead);
    }

    private void OnRead(NativeActivityContext context, ActivityInstance child)
    {
        if (Stopped(context, child) || _batch.Get(context) is not { } batch) return;
        _run.Get(context).Pending = batch.Rows.Count;
        // The variable would keep the batch alive while the next one is read.
        _batch.Set(context, null);
        context.ScheduleAction(Body, batch, OnBatch);
    }

    private void OnBatch(NativeActivityContext context, ActivityInstance child)
    {
        if (Stopped(context, child)) return;
        var run = _run.Get(context);
        RowCount.Set(context, run.Count += run.Pending);
        context.ScheduleActivity(_read, OnRead);
    }

    // A child can still finish normally after a stop. Do not start another batch or report success.
    private static bool Stopped(NativeActivityContext context, ActivityInstance child)
    {
        if (context.IsCancellationRequested) context.MarkCanceled();
        return context.IsCancellationRequested || child.State != ActivityInstanceState.Closed;
    }

    private sealed class Run(string path, int size, string[] columns, string[] text)
    {
        private RowSource? _source;
        internal long Pending, Count;

        internal DataTable? Next(CancellationToken cancellation)
        {
            _source ??= RowSource.Open(path, columns, text, cancellation);
            try { return _source.ReadBatch(size, Limits.BatchBytes, cancellation); }
            finally { _source.Close(); }
        }
    }

    private sealed class ReadBatch(Variable<Run> run, Variable<DataTable?> batch) : DataActivity
    {
        public InArgument<Run> Source { get; set; } = new(run);

        public OutArgument<DataTable?> Batch { get; set; } = new(batch);

        private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
        {
            var source = Source.Get(context);
            return cancellation =>
            {
                var table = source.Next(cancellation);
                return done => Batch.Set(done, table);
            };
        }
    }
}
