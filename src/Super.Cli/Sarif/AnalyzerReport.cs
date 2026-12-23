using System.Text.Json;

namespace Super.Cli.Sarif;

internal sealed record AnalyzerFinding(string RuleId, string RuleName, string Level, string Description,
    string Recommendation, string? DocumentationLink, string FilePath, string? IdRef, string? DisplayName,
    string? ItemType, string? ItemName);

internal sealed record AnalyzerReport(string Source, IReadOnlyList<AnalyzerFinding> Findings)
{
    internal static AnalyzerReport Parse(string json, bool studio = false)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw InvalidReport();
            return studio ? Studio(root) : Cli(root);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // JSON diagnostics can include workflow paths and text from the report.
            throw InvalidReport();
        }
    }

    private static AnalyzerReport Cli(JsonElement root)
    {
        // Analyze succeeds even with errors unless --stop-on-rule-violation was requested.
        // An ordinary tool failure must never become a clean SARIF run.
        bool stopped = (Required(root, "Result"), Required(root, "Code")) switch
        {
            ("Success", "Analyze") => false,
            ("Failure", "AnalyzeRuleViolation") when Text(root, "ErrorCode") == "execution_failed" => true,
            _ => throw InvalidReport()
        };
        var data = Field(root, "Data", JsonValueKind.Object);
        Field(data, "Success", stopped ? JsonValueKind.False : JsonValueKind.True);
        var summary = Field(data, "Summary", JsonValueKind.Object);
        var findings = Field(data, "Findings", JsonValueKind.Array);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Critical"] = 0, ["Error"] = 0, ["Warning"] = 0, ["Information"] = 0, ["Verbose"] = 0
        };
        var result = new List<AnalyzerFinding>(findings.GetArrayLength());
        foreach (var item in findings.EnumerateArray())
        {
            string level = Required(item, "Level");
            if (!counts.ContainsKey(level)) throw InvalidReport();
            counts[level]++;
            result.Add(Finding(item, level, studio: false));
        }

        if (stopped && counts["Critical"] == 0 && counts["Error"] == 0) throw InvalidReport();
        if (summary.EnumerateObject().Count() != counts.Count) throw InvalidReport();
        foreach (var (level, count) in counts)
            if (!Field(summary, level, JsonValueKind.Number).TryGetInt32(out int reported) || reported != count)
                throw new InvalidDataException("Analyzer counts do not match the reported findings.");
        return new("uip rpa analyze", result);
    }

    private static AnalyzerReport Studio(JsonElement root)
    {
        // Studio.CommandLine.exe uses a dictionary with run-specific keys. The
        // separate .local/.analysis export groups enabled rules and is not this format.
        var result = new List<AnalyzerFinding>();
        foreach (var entry in root.EnumerateObject())
        {
            var item = entry.Value;
            result.Add(Finding(item, Required(item, "ErrorSeverity"), studio: true));
        }
        return new("Studio.CommandLine.exe", result);
    }

    private static AnalyzerFinding Finding(JsonElement item, string level, bool studio)
    {
        string severity = level switch
        {
            "Critical" or "Error" => "error",
            "Warning" => "warning",
            "Information" or "Info" => "note",
            "Verbose" => "none",
            _ => throw InvalidReport()
        };
        // Studio can report a workflow validation error with no associated rule.
        string code = studio ? Text(item, "ErrorCode") ?? "UIPATH-ANALYZER" : Required(item, "ErrorCode");
        string? itemName = null, itemType = null;
        if (studio)
        {
            if (item.TryGetProperty("Item", out var detail) && detail.ValueKind != JsonValueKind.Null)
            {
                itemName = Text(detail, "Name");
                itemType = Text(detail, "Type");
            }
        }
        else
        {
            itemName = Text(item, "AnalyzerItemName");
            itemType = Text(item, "AnalyzerItemType");
        }
        return new(code, Text(item, "RuleName") ?? code, severity, Required(item, "Description"),
            Text(item, "Recommendation") ?? "", Text(item, studio ? "URL" : "DocumentationLink"),
            Required(item, "FilePath"), Text(item, "ActivityIdRef"), Text(item, "ActivityDisplayName"),
            itemType, itemName);
    }

    private static JsonElement Field(JsonElement owner, string key, JsonValueKind kind) =>
        owner.TryGetProperty(key, out var value) && value.ValueKind == kind ? value : throw InvalidReport();

    private static string Required(JsonElement owner, string key) => Text(owner, key) ?? throw InvalidReport();

    private static string? Text(JsonElement owner, string key)
    {
        if (owner.ValueKind != JsonValueKind.Object) throw InvalidReport();
        if (!owner.TryGetProperty(key, out var field) || field.ValueKind == JsonValueKind.Null) return null;
        if (field.ValueKind != JsonValueKind.String) throw InvalidReport();
        string? value = field.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static InvalidDataException InvalidReport() =>
        new("Expected a complete uip rpa analyze JSON report or a Studio command-line dictionary with --studio.");
}
