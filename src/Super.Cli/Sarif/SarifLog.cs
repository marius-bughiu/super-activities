using System.Text.Json;
using System.Text.Json.Serialization;

namespace Super.Cli.Sarif;

/// <summary>One tool run as SARIF 2.1.0. Every command that writes SARIF fills this and calls <see cref="Write"/>.</summary>
/// <remarks>All text is literal. The writer escapes what SARIF would read as a placeholder.</remarks>
internal sealed record SarifLog(string Tool, string RootDescription, IReadOnlyList<SarifRule> Rules,
    IReadOnlyList<SarifResult> Results, object Properties)
{
    internal Uri? InformationUri { get; init; }

    /// <summary>What the tool could not do. Null leaves the invocation out.</summary>
    internal IReadOnlyList<SarifNotification>? Notifications { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal byte[] Write()
    {
        var indices = Rules.Select((rule, i) => (rule.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var run = new
        {
            columnKind = "utf16CodeUnits",
            tool = new
            {
                driver = new
                {
                    name = Tool,
                    informationUri = InformationUri?.AbsoluteUri,
                    rules = Rules.Select(rule => new
                    {
                        id = rule.Id,
                        shortDescription = new { text = rule.Title },
                        fullDescription = new { text = rule.Description },
                        help = new { text = rule.Help },
                        helpUri = rule.HelpUri,
                        defaultConfiguration = new { level = rule.Level },
                        properties = rule.Properties
                    })
                }
            },
            originalUriBaseIds = new { SRCROOT = new { description = new { text = RootDescription } } },
            invocations = Notifications == null ? null : new[]
            {
                new
                {
                    executionSuccessful = Notifications.Count == 0,
                    toolExecutionNotifications = Notifications.Select(note => new
                    {
                        descriptor = new { id = note.Id }, level = "warning", message = Text(note.Message)
                    })
                }
            },
            properties = Properties,
            results = Results.Select(result => new
            {
                ruleId = result.RuleId,
                ruleIndex = indices[result.RuleId],
                level = result.Level,
                kind = result.Level == "none" ? "informational" : "fail",
                message = Text(result.Message),
                locations = new[]
                {
                    new
                    {
                        physicalLocation = new
                        {
                            artifactLocation = new { uri = result.Uri, uriBaseId = "SRCROOT" },
                            region = new
                            {
                                startLine = result.Region.Line, startColumn = result.Region.Column,
                                endLine = result.Region.Line, endColumn = result.Region.EndColumn
                            }
                        }
                    }
                },
                partialFingerprints = result.Fingerprints,
                properties = result.Properties
            })
        };
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["$schema"] = "https://docs.oasis-open.org/sarif/sarif/v2.1.0/errata01/os/schemas/sarif-schema-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[] { run }
        }, Options);
    }

    // SARIF uses numbered message arguments such as {0}.
    private static object Text(string message) => new { text = message.Replace("{", "{{").Replace("}", "}}") };
}

/// <summary>GitHub accepts at most 1024 characters in the title and the description.</summary>
internal sealed record SarifRule(string Id, string Title, string Description, string Help, string? HelpUri, string Level,
    object? Properties = null);

/// <summary>Uri is relative to the root of the repository and already escaped.</summary>
internal sealed record SarifResult(string RuleId, string Level, string Message, string Uri, SarifRegion Region,
    IReadOnlyDictionary<string, string> Fingerprints, object Properties);

/// <summary>A place on one line. Columns start at 1.</summary>
internal readonly record struct SarifRegion(int Line, int Column, int EndColumn);

internal sealed record SarifNotification(string Id, string Message);
