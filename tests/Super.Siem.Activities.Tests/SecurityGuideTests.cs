using System.Activities.Statements;
using System.Text.RegularExpressions;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

// Operators configure the forwarder from docs/security-events.md. Keep its tables and examples true.
public sealed class SecurityGuideTests
{
    // The code spans in each cell of the table rows.
    private static readonly string[][][] Rows =
        [.. Guide.Split('\n').Where(line => line.StartsWith("| `")).Select(line => line.Split(" | ").Select(cell =>
            Regex.Matches(cell, "(`+) ?(.+?) ?\\1").Select(code => code.Groups[2].Value).ToArray()).ToArray())];

    [Fact]
    public void TheEventTableListsTheDefaultMap()
    {
        var listed = Rows.Where(row => row[0].Length == 1 && SecurityActivityMap.Defaults.Values.Contains(row[0][0]))
            .SelectMany(row => row[1].Select(name => row[0][0] + " " + name));
        var defaults = SecurityActivityMap.Defaults.Select(type => type.Value + " " + type.Key.Split('.')[^1]);
        Assert.Equal(defaults.Distinct().Order(), listed.Order());
    }

    [Fact]
    public void TheSettingsTableListsEveryKeyWithItsVariable()
    {
        var listed = Rows.Where(row => row[1] is [['S', 'U', 'P', 'E', 'R', '_', ..]]).Select(row => (row[0][0], row[1][0]));
        Assert.Equal(Settings.Select(name => (name, RunConfiguration.Variable(SecuritySettings.Prefix + name))), listed);
    }

    [Fact]
    public void TheMapAndConnectorExamplesClassifyAsDescribed()
    {
        var map = SecurityActivityMap.Parse(GuideExamples()[1]);
        Assert.Equal("http.request", map.Classify("Company.Activities.UploadFile"));
        Assert.Null(map.Classify("UiPath.Core.Activities.MoveFile"));

        var rules = ActivityRules.Parse(GuideExamples()[2]);
        Assert.Equal("mcp.invoke", rules.For(new Sequence { DisplayName = "Run a Tool (search)" }).SecurityEvent);
        Assert.Null(rules.For(new Sequence { DisplayName = "Send Email" }).SecurityEvent);
    }
}
