using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Edi.Activities;

/// <summary>Splits an X12 or EDIFACT file into complete interchanges with one transaction, group or interchange each.</summary>
[DisplayName("Split EDI Interchange")]
[Description("Splits an X12 or EDIFACT file into complete interchanges with one transaction, group or interchange each.")]
public sealed class SplitEdiInterchange : EdiActivity
{
    internal const string SplitByDescription = "Transaction, Group or Interchange. Each part is a complete interchange with the header of its source.";
    internal const string OutputFolderDescription = "Folder for one file per part. It is created if necessary, and an existing file is an error. Large files need it.";
    internal const string InterchangesDescription = "The parts as texts, if OutputFolder is empty.";
    internal const string FilesDescription = "Paths of the written files in the order of the input, if OutputFolder is set.";

    /// <summary>Creates the activity with its registered name.</summary>
    public SplitEdiInterchange() => DisplayName = "Split EDI Interchange";

    /// <summary>EDI file to read. Set either FilePath or Text.</summary>
    [Description(Input.FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>EDI text to read. Set either FilePath or Text.</summary>
    [Description(Input.TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Encoding of the file, for example iso-8859-1. Defaults to utf-8. A byte or character that does not fit is an error.</summary>
    [Description(Input.EncodingDescription)]
    public InArgument<string> Encoding { get; set; } = new();

    /// <summary>Transaction, Group or Interchange. Each part is a complete interchange with the header of its source.</summary>
    [Description(SplitByDescription)]
    public EdiSplitLevel SplitBy { get; set; }

    /// <summary>Folder for one file per part. It is created if necessary, and an existing file is an error. Large files need it.</summary>
    [Description(OutputFolderDescription)]
    public InArgument<string> OutputFolder { get; set; } = new();

    /// <summary>Stop with an error if a count, a control number or a segment is wrong. Turn it off to continue and read the problems from Issues.</summary>
    [Description(Input.FailOnIssuesDescription)]
    public InArgument<bool> FailOnIssues { get; set; } = true;

    /// <summary>The parts as texts, if OutputFolder is empty.</summary>
    [Description(InterchangesDescription)]
    public OutArgument<string[]> Interchanges { get; set; } = new();

    /// <summary>Paths of the written files in the order of the input, if OutputFolder is set.</summary>
    [Description(FilesDescription)]
    public OutArgument<string[]> Files { get; set; } = new();

    /// <summary>Problems with the columns Segment, SegmentId, Element, Reference and Message. Reference names the transaction. Values of the input never appear.</summary>
    [Description(Input.IssuesDescription)]
    public OutArgument<DataTable> Issues { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var (open, encoding, by) = (Input.Source(FilePath, Text, Encoding, context), Input.Encoding(Encoding, context), Input.Defined(SplitBy, nameof(SplitBy)));
        var (path, folder, fail) = (Input.Optional(FilePath, context), Input.Optional(OutputFolder, context), FailOnIssues.Get(context));
        return cancellation =>
        {
            var issues = new Issues();
            void Check()
            {
                if (fail) issues.ThrowIfAny();
            }
            using var source = open(long.MaxValue);
            var reader = new SegmentReader(source, cancellation);
            string[] files = [], texts = [];
            if (folder is null)
            {
                texts = Splitter.ToTexts(reader, issues, by);
                Check();
            }
            else files = Splitter.ToFiles(reader, issues, by, Path.GetFullPath(folder), path is null ? "interchange" : Path.GetFileNameWithoutExtension(path),
                path is null || Path.GetExtension(path).Length == 0 ? ".edi" : Path.GetExtension(path), encoding, Check);
            return done =>
            {
                Interchanges.Set(done, texts);
                Files.Set(done, files);
                Issues.Set(done, issues.ToTable());
            };
        };
    }
}
