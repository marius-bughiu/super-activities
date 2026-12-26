using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Edi.Activities;

/// <summary>Writes a 997 or 999 for a received X12 file. It accepts or rejects every transaction by its envelope and your own checks.</summary>
[DisplayName("Create X12 Acknowledgment")]
[Description("Writes a 997 or 999 for a received X12 file. It accepts or rejects every transaction by its envelope and your own checks.")]
public sealed class CreateX12Acknowledgment : EdiActivity
{
    internal const string TypeDescription = "Functional997 or Implementation999.";
    internal const string RejectedReferencesDescription = "Control numbers of transactions that your own checks refused, for example from the Reference column of Issues. Use the form group/transaction if a number occurs twice.";
    internal const string AcknowledgmentDescription = "The acknowledgment as text. It is empty if the input contains only acknowledgments, which get no answer.";
    internal const string IsAcceptedDescription = "True if no problem was found and no transaction was rejected.";
    internal const string VersionDescription = "Version in the group header of the acknowledgment. A 999 needs the one that your partner expects. A 997 uses the version of the received group.";

    /// <summary>Creates the activity with its registered name.</summary>
    public CreateX12Acknowledgment() => DisplayName = "Create X12 Acknowledgment";

    /// <summary>EDI file to read. Set either FilePath or Text.</summary>
    [Description(Input.FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>EDI text to read. Set either FilePath or Text.</summary>
    [Description(Input.TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Encoding of the file, for example iso-8859-1. Defaults to utf-8. A byte or character that does not fit is an error.</summary>
    [Description(Input.EncodingDescription)]
    public InArgument<string> Encoding { get; set; } = new();

    /// <summary>Functional997 or Implementation999.</summary>
    [Description(TypeDescription)]
    public X12AcknowledgmentType Type { get; set; }

    /// <summary>Control number of the new interchange and its group. X12 needs a number of up to nine digits. Never use a number twice for one partner.</summary>
    [Description(Input.ControlNumberDescription)]
    [RequiredArgument]
    public InArgument<string> ControlNumber { get; set; } = new();

    /// <summary>Control numbers of transactions that your own checks refused, for example from the Reference column of Issues. Use the form group/transaction if a number occurs twice.</summary>
    [Description(RejectedReferencesDescription)]
    public InArgument<IEnumerable<string>> RejectedReferences { get; set; } = new();

    /// <summary>Version in the group header of the acknowledgment. A 999 needs the one that your partner expects. A 997 uses the version of the received group.</summary>
    [Description(VersionDescription)]
    public InArgument<string> Version { get; set; } = new();

    /// <summary>Date and time in the new header. Defaults to the local time of the robot.</summary>
    [Description(Input.TimestampDescription)]
    public InArgument<DateTime> Timestamp { get; set; } = new();

    /// <summary>File to write, without a byte order mark. An existing file is replaced after the last byte. Leave it empty to use the text only.</summary>
    [Description(Input.OutputPathDescription)]
    public InArgument<string> OutputPath { get; set; } = new();

    /// <summary>The acknowledgment as text. It is empty if the input contains only acknowledgments, which get no answer.</summary>
    [Description(AcknowledgmentDescription)]
    public OutArgument<string> Acknowledgment { get; set; } = new();

    /// <summary>True if no problem was found and no transaction was rejected.</summary>
    [Description(IsAcceptedDescription)]
    public OutArgument<bool> IsAccepted { get; set; } = new();

    /// <summary>Problems with the columns Segment, SegmentId, Element, Reference and Message. Reference names the transaction. Values of the input never appear.</summary>
    [Description(Input.IssuesDescription)]
    public OutArgument<DataTable> Issues { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var (open, encoding, path) = (Input.Source(FilePath, Text, Encoding, context), Input.Encoding(Encoding, context), Input.Optional(OutputPath, context));
        var (number, time) = (NewInterchange.CheckNumber(ControlNumber.Get(context), EdiFormat.X12), Input.Time(Timestamp, context));
        var (rejected, version) = (RejectedReferences.Get(context)?.ToArray() ?? [], Input.Optional(Version, context)?.Trim());
        var type = Input.Defined(Type, nameof(Type));
        if (type == X12AcknowledgmentType.Implementation999 && version is null)
            throw new ArgumentException("A 999 needs Version, for example from the guide of your partner.", nameof(Version));
        return cancellation =>
        {
            var issues = new Issues();
            var answer = new Acknowledgment(EdiFormat.X12, issues);
            using (var source = open(long.MaxValue)) answer.Read(new SegmentReader(source, cancellation, EdiFormat.X12));
            answer.Reject(rejected);
            var document = answer.ToX12(type, number, time, version);
            // An empty file would look like a damaged acknowledgment to a program that sends it.
            var text = document.Interchanges.Count == 0 ? "" : Input.Write(document, path, encoding, cancellation);
            return done =>
            {
                Acknowledgment.Set(done, text);
                IsAccepted.Set(done, answer.IsAccepted);
                Issues.Set(done, issues.ToTable());
            };
        };
    }
}
