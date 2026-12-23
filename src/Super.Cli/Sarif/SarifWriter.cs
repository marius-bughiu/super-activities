using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Super.Cli.Sarif;

internal static class SarifWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static byte[] Write(AnalyzerReport report, SourceMap map, string policy)
    {
        var findings = report.Findings.Select(f => (Finding: f, Location: map.Locate(f)))
            .OrderBy(x => x.Location.Uri, StringComparer.Ordinal).ThenBy(x => x.Location.Line)
            .ThenBy(x => x.Finding.RuleId, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.Description, StringComparer.Ordinal)
            .ThenBy(x => x.Location.Kind, StringComparer.Ordinal)
            .ThenBy(x => x.Location.IdRef, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.DisplayName, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.ItemType, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.ItemName, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.Level, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.RuleName, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.Recommendation, StringComparer.Ordinal)
            .ThenBy(x => x.Finding.DocumentationLink, StringComparer.Ordinal).ToArray();
        var groups = findings.GroupBy(x => x.Finding.RuleId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
        var indices = groups.Select((group, i) => (group.Key, i)).ToDictionary(x => x.Key, x => x.i);
        var perFindingHelp = groups.Where(group => group.Any(x => x.Finding.Level == "note") ||
            group.Select(x => x.Finding.Recommendation).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var rules = groups.Select(group =>
        {
            var rule = group.OrderBy(x => x.Finding.Level switch
            {
                "error" => 0, "warning" => 1, "note" => 2, _ => 3
            }).First().Finding;
            string title = string.IsNullOrWhiteSpace(rule.RuleName) ? rule.RuleId : rule.RuleName;
            if (title.Length > 1024) title = rule.RuleId;
            string help = perFindingHelp.Contains(rule.RuleId) || string.IsNullOrWhiteSpace(rule.Recommendation)
                ? title : rule.Recommendation;
            return new
            {
                id = rule.RuleId,
                shortDescription = new { text = title },
                fullDescription = new { text = help.Length <= 1024 ? help : title },
                help = new { text = help },
                helpUri = PublicLink(rule.DocumentationLink),
                defaultConfiguration = new { level = rule.Level == "none" ? "note" : rule.Level }
            };
        }).ToArray();

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var results = findings.Select(pair =>
        {
            var (finding, location) = pair;
            // Keep the project path and designer identity stable across line
            // moves. upload-sarif adds GitHub's separate primaryLocationLineHash.
            string identity = !string.IsNullOrEmpty(location.IdRef) ? "id:" + location.IdRef :
                !string.IsNullOrEmpty(finding.DisplayName) ? "name:" + finding.DisplayName :
                finding.ItemName is not null ? "item" :
                "message:" + finding.Description;
            // A single activity can own several variables or arguments with
            // the same rule violation. Count repeats only within one item.
            string key = JsonSerializer.Serialize(new[]
            {
                finding.RuleId, location.Uri, identity, finding.ItemType, finding.ItemName
            });
            int occurrence = occurrences.GetValueOrDefault(key);
            occurrences[key] = occurrence + 1;
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{key}:{occurrence}"));

            // Informational rules can place per-file statistics in the recommendation.
            string message = finding.Description;
            if (finding.ItemName is not null)
                message += $" ({finding.ItemType ?? "Item"} {finding.ItemName})";
            if (perFindingHelp.Contains(finding.RuleId) && !string.IsNullOrWhiteSpace(finding.Recommendation))
                message += "\n" + finding.Recommendation;
            // SARIF uses numbered message arguments. Analyzer text is literal.
            message = message.Replace("{", "{{").Replace("}", "}}");
            if (location.Kind == "file") message += " (File-level finding.)";
            return new
            {
                ruleId = finding.RuleId,
                ruleIndex = indices[finding.RuleId],
                level = finding.Level,
                kind = finding.Level == "none" ? "informational" : "fail",
                message = new { text = message },
                locations = new[]
                {
                    new
                    {
                        physicalLocation = new
                        {
                            artifactLocation = new { uri = location.Uri, uriBaseId = "SRCROOT" },
                            region = new
                            {
                                startLine = location.Line, startColumn = location.Column,
                                endLine = location.Line, endColumn = location.EndColumn
                            }
                        }
                    }
                },
                partialFingerprints = new Dictionary<string, string> { ["superActivity/v1"] = Convert.ToHexStringLower(digest) },
                properties = new { locationKind = location.Kind, itemType = finding.ItemType, itemName = finding.ItemName }
            };
        }).ToArray();
        var run = new
        {
            columnKind = "utf16CodeUnits",
            tool = new { driver = new { name = "UiPath Workflow Analyzer", rules } },
            originalUriBaseIds = new { SRCROOT = new { description = new { text = "Repository root" } } },
            properties = new { analyzerSource = report.Source, effectivePolicy = policy },
            results
        };
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["$schema"] = "https://docs.oasis-open.org/sarif/sarif/v2.1.0/errata01/os/schemas/sarif-schema-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[] { run }
        }, Options);
    }

    private static string? PublicLink(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 ? uri.AbsoluteUri : null;
}
