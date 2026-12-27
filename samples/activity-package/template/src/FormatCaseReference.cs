using System.Activities;
using System.ComponentModel;
using System.Globalization;

namespace SampleCompany.Activities;

[DisplayName("Format Case Reference")]
[Description("Turns a case number into a reference such as CASE-000042.")]
public sealed class FormatCaseReference : CodeActivity
{
    internal const string NumberHelp = "Whole number from 1 to 999999.";
    internal const string ReferenceHelp = "CASE- followed by the six-digit case number.";

    public FormatCaseReference() => DisplayName = "Format Case Reference";

    [RequiredArgument, Description(NumberHelp)]
    public InArgument<int> Number { get; set; } = new();

    [Description(ReferenceHelp)]
    public OutArgument<string> Reference { get; set; } = new();

    protected override void Execute(CodeActivityContext context)
    {
        int number = Number.Get(context);
        if (number is < 1 or > 999999)
            throw new ArgumentOutOfRangeException(nameof(Number), NumberHelp);

        Reference.Set(context, "CASE-" + number.ToString("D6", CultureInfo.InvariantCulture));
    }
}
