using System.Activities;
using System.Xml.Linq;
using Super.Activities.Tests;
using Super.Extensions;
using Super.Shared;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>
/// Runs samples/mcp-client. The test replaces only the command that would download a package. The test server has the
/// same echo tool.
/// </summary>
public sealed class SampleTests
{
    private static readonly string Text = WorkflowFile.Read("Sample/Main.xaml");

    private static Activity Load(Server server)
    {
        const string command = "Command=\"npx\"", arguments = """[{&quot;-y&quot;, &quot;@modelcontextprotocol/server-everything@2.5.0&quot;, &quot;stdio&quot;}]""";
        Assert.Contains(command, Text);
        Assert.Contains(arguments, Text);
        var own = "[{" + string.Join(", ", server.Arguments.Select(argument => $"&quot;{argument}&quot;")) + "}]";
        return WorkflowFile.Compile(XDocument.Parse(Text.Replace(command, "Command=\"dotnet\"").Replace(arguments, own)));
    }

    [Fact]
    public async Task TheSampleCallsTheEchoTool()
    {
        using var server = Server.Stdio();
        using var output = new StringWriter();
        var answer = new Slot<string>();
        var main = Load(server);
        var members = ((DynamicActivity)main).Properties;
        members["in_Message"].Value = new InArgument<string>("Hello MCP");
        members["out_Answer"].Value = answer.Out;
        var job = new Job(main, server.Allow("echo"));
        job.App.Extensions.Add<TextWriter>(() => output);
        await job.Succeeds();
        Assert.Equal("Echo: Hello MCP", answer.Value);
        Assert.Contains("Allowed tools: echo", output.ToString());
        Assert.Equal("everything", Job.Field(Assert.Single(job.Records, record => Job.Field(record, "gen_ai.tool.name") == "echo"), TelemetrySchema.Prefix + "ai.server"));
        Assert.All(job.Log, line => Assert.DoesNotContain("Hello MCP", line));
    }

    [Fact]
    public void TheLaunchCommandOfTheSampleIsPinned() =>
        Assert.Null(PackageLauncher.Check("npx", ["-y", "@modelcontextprotocol/server-everything@2.5.0", "stdio"]));
}
