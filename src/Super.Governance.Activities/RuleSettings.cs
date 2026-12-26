using System.Globalization;
using System.IO.Enumeration;
using Super.Shared;
using UiPath.Studio.Activities.Api.Analyzer.Rules;

namespace Super.Governance.Activities;

// Parameters of one rule. Automation Ops and Studio store them as text, so a blank or invalid
// value uses the default. docs/security-rules.md describes each format.
internal sealed class RuleSettings
{
    internal const string SensitiveNames = "SensitiveNames";
    internal const string EntropyThreshold = "EntropyThreshold";
    internal const string AllowedHosts = "AllowedHosts";
    internal const string FeedsParameter = "ApprovedFeeds";
    internal const string ProductionParameter = "ProductionProjects";
    internal const string McpServers = "AllowedMcpServers";
    internal const string Suppressions = "Suppressions";

    private readonly (string Path, string? Item)[] _suppressions;

    internal SecretScanner Scanner { get; }
    internal IReadOnlyList<string> Hosts { get; }
    internal IReadOnlyList<string> ApprovedFeeds { get; }
    internal IReadOnlyList<string> ProductionProjects { get; }
    // JSON in the format of the MCP package, or null.
    internal string? AllowedMcpServers { get; }

    internal RuleSettings(Rule rule)
    {
        Scanner = new(Items(Value(rule, SensitiveNames)), Threshold(Value(rule, EntropyThreshold)));
        Hosts = Items(Value(rule, AllowedHosts));
        ApprovedFeeds = Items(Value(rule, FeedsParameter));
        ProductionProjects = Items(Value(rule, ProductionParameter));
        AllowedMcpServers = Value(rule, McpServers);
        _suppressions = Items(Value(rule, Suppressions)).Select(entry =>
        {
            var parts = entry.Split('|', 2, StringSplitOptions.TrimEntries);
            return (parts[0].Replace('\\', '/'), parts.Length > 1 ? parts[1] : null);
        }).ToArray();
    }

    internal static Parameter Define(string key) => new()
    {
        Key = key,
        LocalizedDisplayName = key switch
        {
            SensitiveNames => "Credential names",
            EntropyThreshold => "Entropy threshold",
            AllowedHosts => "Allowed hosts",
            FeedsParameter => "Approved feeds",
            ProductionParameter => "Production projects",
            McpServers => "Allowed MCP servers",
            _ => "Suppressions",
        },
        DefaultValue = key switch
        {
            SensitiveNames => SecretScanner.DefaultNames,
            EntropyThreshold => SecretScanner.DefaultEntropy.ToString(CultureInfo.InvariantCulture),
            _ => "",
        },
    };

    // "Tests/*" silences whole files. "Main.xaml|Call test service" silences one activity,
    // and "Data/Config.xlsx|Settings*" one group of values.
    internal bool IsSuppressed(string path, string item) => _suppressions.Any(entry =>
        Matches(entry.Path, path.Replace('\\', '/')) && (entry.Item is null || Matches(entry.Item, item)));

    internal static bool Matches(string pattern, string text) => FileSystemName.MatchesSimpleExpression(pattern, text);

    private static string? Value(Rule rule, string key) =>
        rule.Parameters.TryGetValue(key, out var parameter) ? parameter.Value ?? parameter.DefaultValue : null;

    private static string[] Items(string? value) =>
        (value ?? "").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static double Threshold(string? value) =>
        double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double bits) && bits is > 0 and <= 8
            ? bits : SecretScanner.DefaultEntropy;
}
