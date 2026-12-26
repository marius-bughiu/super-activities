using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Banking.Activities;

/// <summary>Reads the answer of the bank to a payment file, a pain.002 message.</summary>
[DisplayName("Read Payment Status Report")]
[Description("Reads the answer of the bank to a payment file, a pain.002 message.")]
public sealed class ReadPaymentStatusReport : BankingActivity
{
    internal const string FilePathDescription = "The pain.002 file from the bank.";
    internal const string OriginalMessageIdDescription = "Message ID of the payment file to which the bank answers.";
    internal const string GroupStatusDescription = "Status of the whole payment file, such as ACCP, PART or RJCT. Empty if the bank sent none.";
    internal const string HasRejectionsDescription = "True if the bank rejected or canceled the file, a batch or a payment, or accepted only a part.";
    internal const string StatusesDescription = "One row for each status of the file, of a batch and of a payment, with the codes and texts of the reasons.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ReadPaymentStatusReport() => DisplayName = "Read Payment Status Report";

    /// <summary>The pain.002 file from the bank.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Message ID of the payment file to which the bank answers.</summary>
    [Description(OriginalMessageIdDescription)]
    public OutArgument<string> OriginalMessageId { get; set; } = new();

    /// <summary>Status of the whole payment file, such as ACCP, PART or RJCT. Empty if the bank sent none.</summary>
    [Description(GroupStatusDescription)]
    public OutArgument<string> GroupStatus { get; set; } = new();

    /// <summary>True if the bank rejected or canceled the file, a batch or a payment, or accepted only a part.</summary>
    [Description(HasRejectionsDescription)]
    public OutArgument<bool> HasRejections { get; set; } = new();

    /// <summary>One row for each status of the file, of a batch and of a payment, with the codes and texts of the reasons.</summary>
    [Description(StatusesDescription)]
    public OutArgument<DataTable> Statuses { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        return cancellation =>
        {
            using var file = BankFile.Open(path);
            var report = StatusReport.Read(file, cancellation);
            return done =>
            {
                OriginalMessageId.Set(done, report.OriginalMessageId);
                GroupStatus.Set(done, report.GroupStatus!);
                HasRejections.Set(done, report.HasRejections);
                Statuses.Set(done, report.Statuses);
            };
        };
    }
}
