using System.Activities;
using System.Security;
using System.Xml.Linq;
using Super.Activities.Tests;
using Xunit;
using static Super.CodingAgents.Activities.Tests.Make;

namespace Super.CodingAgents.Activities.Tests;

/// <summary>Runs samples/coding-agents. The test only adds the program that stands in for Claude Code.</summary>
public sealed class SampleTests
{
    [Fact]
    public async Task TheSampleReturnsAStructuredAnswer()
    {
        using var agent = new Agent();
        using var output = new StringWriter();
        var answer = new Slot<string>();
        var text = WorkflowFile.Read("Sample/Main.xaml");
        const string start = "Agent=\"ClaudeCode\"";
        Assert.Contains(start, text);
        var main = WorkflowFile.Compile(XDocument.Parse(text.Replace(start, $"{start} Program=\"{Agent.Program}\" " +
            $"EnvironmentVariables=\"[New Dictionary(Of String, String) From {{{{&quot;DOTNET_ROOT&quot;, &quot;{Agent.Runtime}&quot;}}}}]\"")));
        var members = ((DynamicActivity)main).Properties;
        members["in_Folder"].Value = new InArgument<string>(agent.Work);
        members["in_ApiKey"].Value = In<SecureString>(Job.Secret(Agent.Key));
        members["in_Question"].Value = new InArgument<string>(agent.Script([Agent.Result(structured: """{"answer":"Yes","files":[]}""")]));
        members["out_Answer"].Value = answer.Out;
        var job = new Job(main);
        job.App.Extensions.Add<TextWriter>(() => output);
        await job.Succeeds();
        Assert.Equal("""{"answer":"Yes","files":[]}""", answer.Value);
        Assert.Contains("Output tokens: 40", output.ToString());
        // OpenAI refuses a schema without it, and the README says how to use Codex.
        Assert.Contains("\"additionalProperties\":false", agent.Arguments[Array.IndexOf(agent.Arguments, "--json-schema") + 1]);
        Assert.Contains("--max-turns 20 --max-budget-usd 1 ", string.Join(' ', agent.Arguments));
    }
}
