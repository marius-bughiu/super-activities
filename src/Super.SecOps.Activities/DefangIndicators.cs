using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>
/// Makes the indicators in a text harmless to click, for example hxxps://login[.]example. Everything else in the
/// text stays as it is.
/// </summary>
[DisplayName(Name)]
[Description("Makes the URLs, domains, IP addresses and email addresses in a text harmless to click, for example hxxps://login[.]example. The rest of the text stays as it is.")]
public sealed class DefangIndicators : CodeActivity
{
    internal const string TextDescription = "One indicator or a whole text with up to 4,000,000 characters.";
    internal const string IncludeUncertainDescription = "Also defang values that look like a file name, version number, code or prose, such as setup.zip. Off by default.";
    internal const string ResultDescription = "The text with defanged indicators, including URLs inside the path or query of a URL. Refang Indicators restores it.";
    private const string Name = "Defang Indicators";

    /// <summary>Creates a Defang Indicators activity.</summary>
    public DefangIndicators() => DisplayName = Name;

    /// <summary>One indicator or a whole text.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Also defangs values that are probably no indicators.</summary>
    [Description(IncludeUncertainDescription)]
    public InArgument<bool> IncludeUncertain { get; set; } = new();

    /// <summary>Path of a newer Public Suffix List file.</summary>
    [Description(ExtractIocs.SuffixListPathDescription)]
    public InArgument<string> SuffixListPath { get; set; } = new();

    /// <summary>The text with defanged indicators.</summary>
    [Description(ResultDescription)]
    public OutArgument<string> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result.Set(context, IndicatorText.Defang(Text.Get(context) ?? "", PublicSuffixList.Load(SuffixListPath.Get(context)), IncludeUncertain.Get(context)));
}
