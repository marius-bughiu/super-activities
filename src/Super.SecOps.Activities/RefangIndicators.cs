using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>Restores the live form of the defanged indicators in a text. Everything else stays as it is.</summary>
[DisplayName(Name)]
[Description("Restores the live form of defanged indicators in a text, such as hxxp, [.], (dot) and [@]. The rest of the text stays as it is.")]
public sealed class RefangIndicators : CodeActivity
{
    internal const string ResultDescription = "The text with live indicators. Do not post it where a reader could click them.";
    private const string Name = "Refang Indicators";

    /// <summary>Creates a Refang Indicators activity.</summary>
    public RefangIndicators() => DisplayName = Name;

    /// <summary>One indicator or a whole text.</summary>
    [RequiredArgument, Description(DefangIndicators.TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Path of a newer Public Suffix List file.</summary>
    [Description(ExtractIocs.SuffixListPathDescription)]
    public InArgument<string> SuffixListPath { get; set; } = new();

    /// <summary>The text with live indicators.</summary>
    [Description(ResultDescription)]
    public OutArgument<string> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result.Set(context, IndicatorText.Refang(Text.Get(context) ?? "", PublicSuffixList.Load(SuffixListPath.Get(context))));
}
