using System.Activities;
using System.ComponentModel;
using System.Data;
using System.Text.Json;

namespace Super.Edi.Activities;

/// <summary>Inputs and outputs of the two activities that write EDI.</summary>
public abstract class BuildEdiActivity : EdiActivity
{
    internal const string JsonDescription = "JSON text of Parse with complete interchanges. If Header is set, one object with the names of your map, or an array with one object per transaction.";
    internal const string TablesDescription = "Tables of Parse. If Header is set, the tables of your map, with one row in the first table per transaction. Set either Json or Tables.";
    internal const string HeaderDescription = "Header segments of a new interchange as your partner expects them, for example ISA and GS or UNB. Date, time and control numbers are replaced. Leave it empty to write complete interchanges.";
    internal const string OutputDescription = "The EDI text with correct counts and control numbers.";

    private readonly EdiFormat _format;

    private protected BuildEdiActivity(EdiFormat format) => _format = format;

    /// <summary>JSON text of Parse with complete interchanges. If Header is set, one object with the names of your map, or an array with one object per transaction.</summary>
    [Description(JsonDescription)]
    public InArgument<string> Json { get; set; } = new();

    /// <summary>Tables of Parse. If Header is set, the tables of your map, with one row in the first table per transaction. Set either Json or Tables.</summary>
    [Description(TablesDescription)]
    public InArgument<DataSet> Tables { get; set; } = new();

    /// <summary>Your JSON map, or an array of maps, that names the fields and loops of a transaction type. The package has no maps of the standards.</summary>
    [Description(Input.MapDescription)]
    public InArgument<string> Map { get; set; } = new();

    /// <summary>Header segments of a new interchange as your partner expects them, for example ISA and GS or UNB. Date, time and control numbers are replaced. Leave it empty to write complete interchanges.</summary>
    [Description(HeaderDescription)]
    public InArgument<string> Header { get; set; } = new();

    /// <summary>Control number of the new interchange and its group. X12 needs a number of up to nine digits. Never use a number twice for one partner.</summary>
    [Description(Input.ControlNumberDescription)]
    public InArgument<string> ControlNumber { get; set; } = new();

    /// <summary>Date and time in the new header. Defaults to the local time of the robot.</summary>
    [Description(Input.TimestampDescription)]
    public InArgument<DateTime> Timestamp { get; set; } = new();

    /// <summary>File to write, without a byte order mark. An existing file is replaced after the last byte. Leave it empty to use the text only.</summary>
    [Description(Input.OutputPathDescription)]
    public InArgument<string> OutputPath { get; set; } = new();

    /// <summary>Encoding of the file, for example iso-8859-1. Defaults to utf-8. A byte or character that does not fit is an error.</summary>
    [Description(Input.EncodingDescription)]
    public InArgument<string> Encoding { get; set; } = new();

    /// <summary>The EDI text with correct counts and control numbers.</summary>
    [Description(OutputDescription)]
    public OutArgument<string> Output { get; set; } = new();

    private protected sealed override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        // The copy keeps the work independent of later changes in the workflow.
        var (json, tables, maps) = (Input.Optional(Json, context), Tables.Get(context)?.Copy(), EdiMap.Parse(Map.Get(context), _format));
        if (json is null == tables is null) throw new ArgumentException("Set either Json or Tables.");
        var (header, path, encoding) = (Input.Optional(Header, context), Input.Optional(OutputPath, context), Input.Encoding(Encoding, context));
        var (number, time) = (Input.Optional(ControlNumber, context), Input.Time(Timestamp, context));
        if (header is null && number is not null) throw new ArgumentException("ControlNumber is only used together with Header.", nameof(ControlNumber));
        if (header is not null)
        {
            if (maps.Length != 1) throw new ArgumentException("Header needs a Map with exactly one transaction type.", nameof(Map));
            number = NewInterchange.CheckNumber(number, _format);
        }
        return cancellation =>
        {
            using var parsed = json is null ? null : DocumentJson.Parse(json);
            EdiDocument document;
            if (header is not null)
            {
                var items = parsed is null ? DocumentTables.Read(tables!, maps[0])
                    : parsed.RootElement.ValueKind == JsonValueKind.Array
                        ? parsed.RootElement.EnumerateArray().Select((one, at) => DocumentJson.ReadItem(one, maps[0].Root, $"[{at}]")).ToList()
                        : [DocumentJson.ReadItem(parsed.RootElement, maps[0].Root, maps[0].Root.Name)];
                document = NewInterchange.Create(header, _format, number!, time, maps[0], items);
            }
            else document = parsed is null ? DocumentTables.Read(tables!, _format) : DocumentJson.Read(parsed.RootElement, _format, maps);
            if (document.Interchanges.Count == 0) throw new InvalidDataException("There is no interchange to write.");
            var text = Input.Write(document, path, encoding, cancellation);
            return done => Output.Set(done, text);
        };
    }
}
