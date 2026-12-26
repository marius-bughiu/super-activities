using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.AgentDocs;
using Super.Cli.Dependencies;
using Xunit;

namespace Super.Cli.Tests.AgentDocs;

/// <summary>Compares the pages in docs/ with the code.</summary>
public sealed class AgentDocsGuideTests
{
    private static readonly string Guide = Read("agent-docs.md");

    [Fact]
    public void TheGuideListsEveryFolderAndItsAgents()
    {
        var rows = Rows(Section(Guide, "### Skills")).SelectMany(row => Regex.Matches(row[0], "`([^`]+)`").Select(match => (match.Groups[1].Value, row[1])));
        Assert.Equal(AgentSource.ProjectFolders.Order(), rows.Order());
    }

    [Fact]
    public void TheGuideListsEveryRuleWithItsDefault()
    {
        using var defaults = JsonDocument.Parse(Policy.DefaultText);
        var policy = Policy.Parse("{}").AgentDocs;
        var rows = Rows(Section(Guide, "## What each finding means"));
        Assert.Equal(AgentRule.All.Select(rule => rule.Id), rows.Select(row => row[0][1..14]));
        foreach (var (rule, row) in AgentRule.All.Zip(rows))
        {
            Assert.Equal(rule.Title, row[1]);
            Assert.Equal(AuditWriter.Name(rule.Severity(policy)), row[2].Trim('`'));
            Assert.Equal(row[2].Trim('`'), defaults.RootElement.GetProperty("agentDocs").GetProperty(row[3].Trim('`')).GetString());
            // The help link of the SARIF report ends at this heading.
            Assert.Contains($"\n### {rule.Id}\n", Guide);
        }
    }

    [Fact]
    public void TheExampleOfAPolicyIsValid()
    {
        var policy = Policy.Parse(Regex.Match(Guide, "```json\n(.*?)```", RegexOptions.Singleline).Groups[1].Value);
        Assert.Equal((Severity.Medium, "SUPER-SUP-003"), (policy.FailOn, Assert.Single(policy.Accepted).Rule));
    }

    // Our own packages must have no finding at all, and each host needs a reason on the page.
    [Fact]
    public void TheContentPolicyOfThisRepositoryIsTheOneThatCiUses()
    {
        var policy = Policy.Parse(Read("agent-docs-policy.json"));
        Assert.Equal((Severity.Info, 0), (policy.FailOn, policy.Accepted.Length));
        Assert.All(AgentRule.All, rule => Assert.NotEqual(Severity.Off, rule.Severity(policy.AgentDocs)));
        Assert.Equal(policy.AgentDocs.ApprovedHosts, Rows(Read("agent-docs-policy.md")).Select(row => row[0].Trim('`')));
        Assert.Contains("deps agent-docs\n          --feed artifacts --policy tools/release-checks/agent-docs-policy.json", Read("ci.yml"));
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "agent-docs", name)).ReplaceLineEndings("\n");

    private static string Section(string text, string heading)
    {
        string rest = text[(text.IndexOf(heading + "\n", StringComparison.Ordinal) + heading.Length)..];
        return rest[..rest.IndexOf("\n#", StringComparison.Ordinal)];
    }

    private static string[][] Rows(string text) => [.. text.Split('\n').Where(line => line.StartsWith("| ", StringComparison.Ordinal)).Skip(2)
        .Select(line => line.Trim('|', ' ').Split(" | "))];
}
