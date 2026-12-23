using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>
/// Compares indicators with a block list or allow list. Ranges such as 203.0.113.0/24 cover their addresses and
/// *.example.com covers the names below example.com.
/// </summary>
[DisplayName(Name)]
[Description("Compares indicators with a list or DataTable column. Understands IP ranges, *.example.com and defanged values on both sides.")]
public sealed class MatchIndicators : CodeActivity
{
    internal const string IndicatorsDescription = "Indicators from Extract IOCs or Parse STIX Bundle, or a list of texts such as the addresses in a log.";
    internal const string ListDescription = "Block list or allow list: a list of texts, an array of indicators or a DataTable.";
    internal const string ColumnDescription = "Column of the DataTable that has the values. By default the first column.";
    internal const string IncludeSubdomainsDescription = "Let a domain in the list also cover the names below it. Off by default, so only entries such as *.example.com do.";
    internal const string MatchesDescription = "Each indicator that the list covers, with the most specific entry and its position.";
    internal const string UnmatchedDescription = "The indicators that the list does not cover.";
    internal const string UnrecognizedDescription = "Texts from both inputs that are no indicators and were not compared. Check it for typing errors in the list.";
    private const string Name = "Match Indicators";

    /// <summary>Creates a Match Indicators activity.</summary>
    public MatchIndicators() => DisplayName = Name;

    /// <summary>Indicators or texts to look up.</summary>
    [RequiredArgument, Description(IndicatorsDescription)]
    public InArgument<object> Indicators { get; set; } = new();

    /// <summary>The list to compare with.</summary>
    [RequiredArgument, Description(ListDescription)]
    public InArgument<object> List { get; set; } = new();

    /// <summary>Column of a DataTable.</summary>
    [Description(ColumnDescription)]
    public InArgument<string> Column { get; set; } = new();

    /// <summary>Lets every domain in the list cover the names below it.</summary>
    [Description(IncludeSubdomainsDescription)]
    public InArgument<bool> IncludeSubdomains { get; set; } = new();

    /// <summary>Indicators that the list covers.</summary>
    [Description(MatchesDescription)]
    public OutArgument<IndicatorMatch[]> Matches { get; set; } = new();

    /// <summary>Indicators that the list does not cover.</summary>
    [Description(UnmatchedDescription)]
    public OutArgument<Indicator[]> Unmatched { get; set; } = new();

    /// <summary>Texts that are no indicators.</summary>
    [Description(UnrecognizedDescription)]
    public OutArgument<string[]> Unrecognized { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var list = new Watchlist(IncludeSubdomains.Get(context));
        var (matches, unmatched, unrecognized) = (new List<IndicatorMatch>(), new List<Indicator>(), new List<string>());
        foreach (var (item, index) in IndicatorInput.Read(List.Get(context), "List", Column.Get(context)))
            if (!list.Add(item, index))
                unrecognized.Add((string)item);
        foreach (var (item, _) in IndicatorInput.Read(Indicators.Get(context), "Indicators"))
        {
            if ((item as Indicator ?? IndicatorScanner.Classify((string)item, PublicSuffixList.Bundled)) is not { } indicator)
                unrecognized.Add((string)item);
            else if (list.Find(indicator) is { } match)
                matches.Add(match);
            else
                unmatched.Add(indicator);
        }
        Matches.Set(context, matches.ToArray());
        Unmatched.Set(context, unmatched.ToArray());
        Unrecognized.Set(context, unrecognized.ToArray());
    }
}
