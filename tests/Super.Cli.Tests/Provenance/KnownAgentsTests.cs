using Super.Cli.Provenance;
using Xunit;

namespace Super.Cli.Tests.Provenance;

public sealed class KnownAgentsTests
{
    private static string? In(string message, string author = "Jo Example <jo@example.com>", string? committer = null) =>
        KnownAgents.In(new("id", [], author, committer ?? author, message)).FirstOrDefault();

    [Theory]
    // What the tools write by default. The sources are in known-agents.json.
    [InlineData("Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>", "claude-code")]
    [InlineData("Claude-Session: https://claude.ai/code/session_1", "claude-code")]
    [InlineData("Co-authored-by: Codex <noreply@openai.com>", "codex")]
    [InlineData("Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>", "copilot")]
    [InlineData("Co-authored-by: Copilot <copilot@github.com>", "copilot")]
    [InlineData("Agent-Logs-Url: https://github.com/octo/repo/sessions/1", "copilot")]
    [InlineData("Co-authored-by: Cursor <cursoragent@cursor.com>", "cursor")]
    [InlineData("Made-with: Cursor", "cursor")]
    [InlineData("Made with Cursor", "cursor")]
    [InlineData("Co-authored-by: Antigravity <antigravity@google.com>", "antigravity")]
    // The conventions of the Linux kernel and of Apache, also for an unknown tool.
    [InlineData("Assisted-by: Claude:claude-3-opus coccinelle sparse", "claude-code")]
    [InlineData("Assisted-by: LLM", "LLM")]
    [InlineData("assisted-by : gemini:gemini-3-pro", "gemini-cli")]
    [InlineData("Assisted-by:\n  in-house:v2", "in-house")]
    [InlineData("Generated-by: Codex CLI 1.2", "codex")]
    [InlineData("Generated-by: Copilot 1.2", "copilot")]
    // A squash merge has the trailers of its commits in the middle.
    [InlineData("* First\n\nCo-authored-by: Codex <noreply@openai.com>\n\n* Second\n\nLast paragraph", "codex")]
    [InlineData("  Co-authored-by: Codex <noreply@openai.com>\r", "codex")]
    // No agent wrote these.
    [InlineData("Assisted-by:", null)]
    [InlineData("Made-with: Care", null)]
    [InlineData("Reviewed-by: Copilot <copilot@github.com>", null)]
    [InlineData("Co-authored-by: Claude Monet <monet@example.com>", null)]
    [InlineData("Co-authored-by: Sam Cursor <sam@example.com>", null)]
    [InlineData("The Assisted-by trailer is optional", null)]
    [InlineData("", null)]
    public void ATrailerNamesTheAgent(string trailer, string? agent) => Assert.Equal(agent, In("Change it\n\n" + trailer));

    [Fact]
    public void ACommitCanNameSeveralAgents() => Assert.Equal(["copilot", "codex", "claude-code", "in-house"], KnownAgents.In(new("id", [], "Copilot <copilot@github.com>",
        "Codex <noreply@openai.com>", "Change it\n\nCo-Authored-By: Claude <noreply@anthropic.com>\nAssisted-by: in-house:v2")));

    [Fact]
    public void TheAuthorAndTheCommitterNameTheAgent()
    {
        Assert.Equal("copilot", In("Change it", "copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>"));
        Assert.Equal("cursor", In("Change it", "Cursor Agent <cursoragent@cursor.com>"));
        Assert.Equal("claude-code", In("Change it", committer: "Claude <noreply@anthropic.com>"));
        Assert.Null(In("Merge", committer: "GitHub <noreply@github.com>"));
    }

    [Theory]
    // The author that anthropics/claude-code-action sets, with the ID of its input bot_id, and the GitHub App itself.
    [InlineData("claude[bot] <41898282+claude[bot]@users.noreply.github.com>", "claude-code")]
    [InlineData("claude[bot] <209825114+claude[bot]@users.noreply.github.com>", "claude-code")]
    [InlineData("claude[bot] <41898282+claude[bot]@users.noreply.github.example.com>", "claude-code")]
    [InlineData("anthropic-code-agent[bot] <242468646+Claude@users.noreply.github.com>", "claude-code")]
    [InlineData("chatgpt-codex-connector[bot] <199175422+chatgpt-codex-connector[bot]@users.noreply.github.com>", "codex")]
    [InlineData("openai-code-agent[bot] <242516109+Codex@users.noreply.github.com>", "codex")]
    [InlineData("cursor[bot] <206951365+cursor[bot]@users.noreply.github.com>", "cursor")]
    [InlineData("gemini-cli[bot] <218312386+gemini-cli[bot]@users.noreply.github.com>", "gemini-cli")]
    [InlineData("gemini-code-assist[bot] <176961590+gemini-code-assist[bot]@users.noreply.github.com>", "gemini-cli")]
    // Bots that are no coding agents, and a person with the name of an agent.
    [InlineData("dependabot[bot] <49699333+dependabot[bot]@users.noreply.github.com>", null)]
    [InlineData("github-actions[bot] <41898282+github-actions[bot]@users.noreply.github.com>", null)]
    [InlineData("Jo Example <1+codex@users.noreply.github.com>", null)]
    public void TheGitHubAppsOfTheAgentsAreKnown(string identity, string? agent)
    {
        // The GitHub Action adds the person who asked for the change. This does not make it the work of a person.
        Assert.Equal(agent, In("Change it\n\nCo-authored-by: Jo Example <jo@example.com>", identity));
        Assert.Equal(agent, In("Accept a suggestion\n\nCo-authored-by: " + identity));
        if (agent != null) Assert.True(KnownAgents.IsNoPerson(identity));
    }

    [Fact]
    public void EveryAgentHasASourceAndADate()
    {
        Assert.Equal(["claude-code", "codex", "copilot", "cursor", "gemini-cli", "antigravity"], KnownAgents.All.Select(agent => agent.Id));
        foreach (var agent in KnownAgents.All)
        {
            Assert.StartsWith("https://", agent.Source);
            Assert.True(DateOnly.TryParseExact(agent.Checked, "yyyy-MM-dd", out _));
            Assert.NotEmpty(agent.Note);
            Assert.True(KnownAgents.IsNoPerson(agent.Id));
            foreach (string mail in agent.Emails) Assert.True(KnownAgents.IsNoPerson($"Jo Example <{mail.Replace("*", "1")}>"));
        }
    }
}
