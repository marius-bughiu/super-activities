using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.SecOps.Activities;

/// <summary>
/// Finds IP addresses, domains, URLs, email addresses, hashes, CVE identifiers and ATT&amp;CK techniques in a
/// text, whether they are defanged or not. Nothing in the text is opened or resolved.
/// </summary>
[DisplayName(Name)]
[Description("Finds IP addresses, domains, URLs, email addresses, hashes, CVE IDs and ATT&CK techniques in a text, including defanged ones. Makes no network calls.")]
public sealed class ExtractIocs : CodeActivity
{
    internal const string TextDescription = "Text of a report, email or ticket with up to 4,000,000 characters. Read a PDF or HTML file as text first.";
    internal const string ExcludeNonPublicDescription = "Leave out private, reserved and documentation addresses, local names and URLs with such a host. Off by default.";
    internal const string IncludeDuplicatesDescription = "Return every occurrence. By default only the first one with the same type and normalized value is returned.";
    internal const string IncludeUncertainDescription = "Also return values that look like a file name, version number, code or prose, such as setup.zip. Hints says why. Off by default.";
    internal const string SuffixListPathDescription = "Optional path of a newer Public Suffix List file. By default the copy in the package decides which names are domains.";
    internal const string IndicatorsDescription = "The indicators in the order of the text, or an empty array.";
    internal const string TableDescription = "The same indicators as a DataTable with the columns Type, Value, Normalized, Offset, IsDefanged and Hints.";
    private const string Name = "Extract IOCs";

    /// <summary>Creates an Extract IOCs activity.</summary>
    public ExtractIocs() => DisplayName = Name;

    /// <summary>Text to search.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Leaves out addresses and names that do not exist on the public internet.</summary>
    [Description(ExcludeNonPublicDescription)]
    public InArgument<bool> ExcludeNonPublic { get; set; } = new();

    /// <summary>Returns every occurrence of a value.</summary>
    [Description(IncludeDuplicatesDescription)]
    public InArgument<bool> IncludeDuplicates { get; set; } = new();

    /// <summary>Also returns values that are probably no indicators.</summary>
    [Description(IncludeUncertainDescription)]
    public InArgument<bool> IncludeUncertain { get; set; } = new();

    /// <summary>Path of a newer Public Suffix List file.</summary>
    [Description(SuffixListPathDescription)]
    public InArgument<string> SuffixListPath { get; set; } = new();

    /// <summary>The indicators in the order of the text.</summary>
    [Description(IndicatorsDescription)]
    public OutArgument<Indicator[]> Indicators { get; set; } = new();

    /// <summary>The same indicators as a DataTable.</summary>
    [Description(TableDescription)]
    public OutArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var found = Find(Text.Get(context), PublicSuffixList.Load(SuffixListPath.Get(context)), IncludeUncertain.Get(context));
        if (ExcludeNonPublic.Get(context))
            found = found.Where(static one => !one.Hints.HasFlag(IndicatorHints.NonPublicHost));
        if (!IncludeDuplicates.Get(context))
            found = found.DistinctBy(static one => (one.Type, one.Normalized));
        var indicators = found.ToArray();
        Indicators.Set(context, indicators);
        Table.Set(context, CreateTable(indicators));
    }

    internal static IEnumerable<Indicator> Find(string? text, PublicSuffixList suffixes, bool includeUncertain) =>
        IndicatorScanner.Scan(new SourceText(text ?? ""), suffixes, includeUncertain).Select(static found => found.Indicator);

    private static DataTable CreateTable(Indicator[] indicators)
    {
        var table = new DataTable("Indicators")
        {
            Columns =
            {
                nameof(Indicator.Type), nameof(Indicator.Value), nameof(Indicator.Normalized),
                { nameof(Indicator.Offset), typeof(int) }, { nameof(Indicator.IsDefanged), typeof(bool) }, nameof(Indicator.Hints)
            }
        };
        foreach (var one in indicators)
            table.Rows.Add(one.Type.ToString(), one.Value, one.Normalized, one.Offset, one.IsDefanged, one.Hints.ToString());
        return table;
    }
}
