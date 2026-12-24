using System.Text.Json.Nodes;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Guard;

public sealed class GuardPolicyTests : IDisposable
{
    private readonly GuardFolder _guard = new();
    public void Dispose() => _guard.Dispose();

    [Fact]
    public void APolicyChangesClassesGroupsAndSingleCommands()
    {
        string policy = _guard.Policy("""
            {"version":1,"classes":{"tenantWrite":"deny","credentialRead":"ask"},"unknown":"ask",
             "commands":{"or jobs":"ask","or jobs start":"allow"}}
            """);
        Assert.Equal("allow", _guard.Decide("uip or jobs start Key", policy: policy));
        Assert.Equal("ask", _guard.Decide("uip or jobs stop Key", policy: policy));
        Assert.Equal("ask", _guard.Decide("uip or jobs list", policy: policy));
        Assert.Equal("deny", _guard.Decide("uip or queues create Name", policy: policy));
        Assert.Equal("ask", _guard.Decide("uip or assets get-asset-value Key", policy: policy));
        Assert.Equal("ask", _guard.Decide("uip rpa obliterate", policy: policy));
        Assert.Equal("ask", _guard.Decide("ssh host uip rpa publish", policy: policy));
        // The classes that the file leaves out keep their default.
        Assert.Equal("deny", _guard.Decide("uip or queues delete Key", policy: policy));
        // Codex runs the command when a hook asks.
        Assert.Equal("deny", _guard.Decide("uip rpa obliterate", "codex", policy));
        Assert.Contains(_guard.Records(), record => record["agent.rule"] == "command: or jobs start");
    }

    [Theory]
    [InlineData("", "invalid near line")]
    [InlineData("{", "invalid near line")]
    [InlineData("[]", "must be an object")]
    [InlineData("{}", "version must be 1")]
    [InlineData("""{"version":2}""", "version must be 1")]
    [InlineData("""{"version":"1"}""", "version must be 1")]
    [InlineData("""{"version":1,"version":1}""", "invalid near line")]
    [InlineData("""{"version":1,"class":{}}""", "\"class\" is not a policy entry")]
    [InlineData("""{"version":1,"classes":{"writes":"deny"}}""", "\"writes\"")]
    [InlineData("""{"version":1,"classes":{"publish":"never"}}""", "\"publish\" must be allow, ask or deny")]
    [InlineData("""{"version":1,"classes":{"publish":null}}""", "\"publish\" must be allow, ask or deny")]
    [InlineData("""{"version":1,"unknown":"allow"}""", "unknown must be ask or deny")]
    [InlineData("""{"version":1,"commands":{"rpa obliterate":"allow"}}""", "\"rpa obliterate\"")]
    [InlineData("""{"version":1,"tenants":"Dev"}""", "tenants must be a list")]
    [InlineData("""{"version":1,"tenants":["Dev","dev"]}""", "different names")]
    [InlineData("""{"version":1,"folders":[""]}""", "different names")]
    public void AnInvalidPolicyDeniesEveryUipCommandAndSaysWhy(string text, string message)
    {
        string policy = _guard.Policy(text);
        string answer = _guard.Send(GuardFolder.Payload("claude-code", "uip rpa analyze"), policy: policy);
        Assert.Equal("deny", GuardFolder.Decision(answer));
        Assert.Contains(message, JsonNode.Parse(answer)!["hookSpecificOutput"]!["permissionDecisionReason"]!.GetValue<string>());
        Assert.Equal("policy", Assert.Single(_guard.Records())["agent.rule"]);
        // Other commands do not depend on the file.
        Assert.Equal("none", _guard.Decide("git status", policy: policy));
    }

    [Fact]
    public void AMissingPolicyFileDenies() =>
        Assert.Equal("deny", _guard.Decide("uip rpa analyze", policy: Path.Combine(_guard.Root, "missing.json")));

    [Theory]
    [InlineData("uip rpa analyze", "allow")]
    [InlineData("uip or jobs list --tenant Dev", "allow")]
    [InlineData("uip or jobs list --tenant=dev --folder-path Shared/Agents", "allow")]
    [InlineData("uip or jobs start Key --tenant Dev --folder-path Shared/Agents", "ask")]
    [InlineData("uip or jobs list", "deny")]
    [InlineData("uip or jobs list --tenant Prod", "deny")]
    [InlineData("uip or jobs list --tenant Dev --tenant Prod", "deny")]
    [InlineData("uip or jobs list --tenant", "deny")]
    [InlineData("uip or jobs list -t Dev", "deny")]
    [InlineData("uip or jobs list --tenant $T", "deny")]
    [InlineData("uip or jobs list --tenant Dev --profile other", "deny")]
    [InlineData("uip --profile other or jobs list --tenant Dev", "deny")]
    [InlineData("uip or jobs list --tenant Dev --folder-path Finance", "deny")]
    [InlineData("uip or jobs list --tenant Dev --all-folders", "deny")]
    // A word behind an option without a value says nothing about it.
    [InlineData("uip or jobs list --tenant Dev --all-folders Shared/Agents", "deny")]
    [InlineData("uip or jobs list --tenant Dev --all-folders=Shared/Agents", "deny")]
    [InlineData("uip or jobs start Key --tenant Dev --all-folders Shared/Agents --folder-path Shared/Agents", "deny")]
    [InlineData("uip or jobs list --tenant Dev --all-tenants Dev", "deny")]
    [InlineData("uip or jobs list --tenant Dev --solution-folder src", "allow")]
    [InlineData("uip or jobs start Key --tenant Dev", "deny")]
    // The first option takes "--tenant" as its value here, so the session tenant would be used.
    [InlineData("uip or jobs start Key --folder-path Shared/Agents --reason --tenant Dev", "deny")]
    [InlineData("uip or jobs list -- --tenant Dev", "deny")]
    [InlineData("UIPATH_TENANT=Prod uip or jobs list --tenant Dev", "deny")]
    [InlineData("export UIPATH_URL=https://example.org; uip or jobs list --tenant Dev", "deny")]
    public void PinsKeepCommandsInTheirTenantsAndFolders(string command, string expected) =>
        Assert.Equal(expected, _guard.Decide(command, policy: _guard.Policy("""{"version":1,"tenants":["Dev"],"folders":["Shared/Agents"]}""")));

    [Theory]
    [InlineData("""{"version":1}""", true)]
    [InlineData("""{"version":1,"unknown":"allow"}""", false)]
    [InlineData("""{"version":2}""", false)]
    [InlineData("""{"version":1,"classes":{"writes":"deny"}}""", false)]
    [InlineData("""{"version":1,"commands":{"or jobs":"never"}}""", false)]
    [InlineData("""{"version":1,"rules":{}}""", false)]
    [InlineData("""{"version":1,"tenants":["Dev","Dev"]}""", false)]
    public void TheSchemaAndTheCommandAgree(string policy, bool valid)
    {
        Assert.Equal(valid, JsonSchemaValidator.Validate(policy, File.ReadAllText(GuardFolder.File("policy.schema.json"))).Length == 0);
        Assert.Equal(valid ? "allow" : "deny", _guard.Decide("uip rpa analyze", policy: _guard.Policy(policy)));
    }
}
