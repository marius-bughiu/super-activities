using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Edi.Activities;

/// <summary>Inputs and outputs of the two activities that read EDI.</summary>
public abstract class ParseEdiActivity : EdiActivity
{
    internal const string JsonDescription = "The interchanges as JSON text. A segment is an array with its identifier and elements. With a map, each transaction has data with your names instead.";
    internal const string TablesDescription = "DataSet with the tables Interchanges and Elements. With a map, one table for each transaction type and loop, connected by Key and ParentKey.";

    private readonly EdiFormat _format;

    private protected ParseEdiActivity(EdiFormat format) => _format = format;

    /// <summary>EDI file to read. Set either FilePath or Text.</summary>
    [Description(Input.FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>EDI text to read. Set either FilePath or Text.</summary>
    [Description(Input.TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Encoding of the file, for example iso-8859-1. Defaults to utf-8. A byte or character that does not fit is an error.</summary>
    [Description(Input.EncodingDescription)]
    public InArgument<string> Encoding { get; set; } = new();

    /// <summary>Your JSON map, or an array of maps, that names the fields and loops of a transaction type. The package has no maps of the standards.</summary>
    [Description(Input.MapDescription)]
    public InArgument<string> Map { get; set; } = new();

    /// <summary>Stop with an error if a count, a control number or a segment is wrong. Turn it off to continue and read the problems from Issues.</summary>
    [Description(Input.FailOnIssuesDescription)]
    public InArgument<bool> FailOnIssues { get; set; } = true;

    /// <summary>The interchanges as JSON text. A segment is an array with its identifier and elements. With a map, each transaction has data with your names instead.</summary>
    [Description(JsonDescription)]
    public OutArgument<string> Json { get; set; } = new();

    /// <summary>DataSet with the tables Interchanges and Elements. With a map, one table for each transaction type and loop, connected by Key and ParentKey.</summary>
    [Description(TablesDescription)]
    public OutArgument<DataSet> Tables { get; set; } = new();

    /// <summary>Problems with the columns Segment, SegmentId, Element, Reference and Message. Reference names the transaction. Values of the input never appear.</summary>
    [Description(Input.IssuesDescription)]
    public OutArgument<DataTable> Issues { get; set; } = new();

    private protected sealed override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var (open, maps, fail) = (Input.Source(FilePath, Text, Encoding, context), EdiMap.Parse(Map.Get(context), _format), FailOnIssues.Get(context));
        // The tables need far more memory than the JSON text, so they are created only if the workflow uses them.
        bool withTables = Tables.Expression is not null;
        return cancellation =>
        {
            var issues = new Issues();
            EdiDocument document;
            using (var source = open(Limits.Characters)) document = DocumentBuilder.Read(new SegmentReader(source, cancellation, _format), issues);
            if (maps.Length > 0) ApplyMaps(document, maps, issues, cancellation);
            if (fail) issues.ThrowIfAny();
            var json = DocumentJson.Write(document, cancellation);
            var tables = !withTables ? null : maps.Length > 0 ? DocumentTables.Write(document, maps, cancellation) : DocumentTables.Write(document, cancellation);
            return done =>
            {
                Json.Set(done, json);
                if (tables is not null) Tables.Set(done, tables);
                Issues.Set(done, issues.ToTable());
            };
        };
    }

    private void ApplyMaps(EdiDocument document, EdiMap[] maps, Issues issues, CancellationToken cancellation)
    {
        foreach (var transaction in document.Interchanges.SelectMany(one => one.Groups).SelectMany(one => one.Transactions))
        {
            cancellation.ThrowIfCancellationRequested();
            if (maps.FirstOrDefault(one => one.Matches(_format, transaction.Header)) is { } map) transaction.Mapped = (map, MapReader.Read(map, transaction, issues));
            else issues.Add(transaction.Header.Number, transaction.Header.Id, _format == EdiFormat.X12 ? 1 : 2, transaction.Reference, "Map has no map for this transaction type.");
        }
    }
}
