using System.Text;
using System.Text.Json;
using Super.Orchestrator;
using Xunit;

namespace Super.Cli.Tests;

public sealed class JobsCommandTests
{
    private static readonly string[] Standalone = ["jobs", "--deployment", "standalone", "--url", "https://orch.example/robot"];
    private static readonly string[] WithPat = [.. Standalone, "--auth", "pat", "--folder-id", "42"];

    [Fact]
    public async Task CloudListsOnlyJobIdentitiesAndStateAndPreservesTheReportedTotal()
    {
        var key = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var jobs = new JobList(2, [new OrchestratorJob(12345678901, key, "Successful"),
            new OrchestratorJob(12345678902, Guid.NewGuid(), "Running")]);
        var result = await RunAsync(["jobs", "--deployment", "cloud", "--organization", "org", "--tenant", "ops",
            "--auth", "external", "--scope", "OR.Default", "--folder-id", "456", "--page-size", "1"],
            Task.FromResult(jobs), cancellation.Token);

        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        var request = Assert.IsType<JobsCommand>(result.Command);
        Assert.Equal("https://cloud.uipath.com/org/ops/orchestrator_/", request.Deployment.BaseUrl.AbsoluteUri);
        Assert.Equal("OR.Default", request.Scope);
        Assert.Equal("X-UIPATH-OrganizationUnitId", request.Folder.Header);
        Assert.Equal("456", request.Folder.Value);
        Assert.Equal(1, request.PageSize);
        Assert.Equal(cancellation.Token, result.Token);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(new[] { "count", "jobs" }, json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(2, json.RootElement.GetProperty("count").GetInt64());
        var items = json.RootElement.GetProperty("jobs");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(new[] { "id", "key", "state" }, items[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(12345678901, items[0].GetProperty("id").GetInt64());
        Assert.Equal(key, items[0].GetProperty("key").GetGuid());
        Assert.Equal("Running", items[1].GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("cloud")]
    [InlineData("suite")]
    public async Task ACustomAuthorityKeepsTheOrganizationTenantAndFolderKey(string deployment)
    {
        string key = Guid.NewGuid().ToString();
        var result = await RunAsync(["jobs", "--deployment", deployment, "--organization", "org", "--tenant", "ops",
            "--auth", "pat", "--url", "https://orch.example:8443", "--folder-key", key]);
        Assert.Equal(0, result.Exit);
        var request = Assert.IsType<JobsCommand>(result.Command);
        Assert.Equal("https://orch.example:8443/org/ops/orchestrator_/", request.Deployment.BaseUrl.AbsoluteUri);
        Assert.Equal("X-UIPATH-FolderKey", request.Folder.Header);
        Assert.Equal(key, request.Folder.Value);
        Assert.Null(request.Scope);
        Assert.Equal(100, request.PageSize);
        Assert.Equal("""{"count":0,"jobs":[]}""", result.Output.Trim());
    }

    [Theory]
    [InlineData("--folder-path", "Shared/Orders", "X-UIPATH-FolderPath")]
    [InlineData("--folder-path-encoded", "Shared/注文", "X-UIPATH-FolderPath-Encoded")]
    public async Task StandalonePreservesTheVirtualDirectoryAndEncodesFolderNamesOnce(string option, string path, string header)
    {
        var result = await RunAsync([.. Standalone, "--auth", "external", "--scope", "OR.Default", option, path]);
        var request = Assert.IsType<JobsCommand>(result.Command);
        Assert.Equal(0, result.Exit);
        Assert.Equal("https://orch.example/robot/", request.Deployment.BaseUrl.AbsoluteUri);
        Assert.Equal("https://orch.example/robot/identity/connect/token", request.Deployment.TokenEndpoint.AbsoluteUri);
        Assert.Equal(header, request.Folder.Header);
        Assert.Equal(path, option == "--folder-path" ? request.Folder.Value :
            Encoding.Unicode.GetString(Convert.FromBase64String(request.Folder.Value)));
    }

    [Theory]
    [InlineData("--auth pat")]
    [InlineData("--auth pat --scope OR.Default --folder-id 42")]
    [InlineData("--auth external --folder-id 42")]
    [InlineData("--auth robot --folder-id 42")]
    [InlineData("--folder-id 42")]
    [InlineData("--auth pat --folder-id 42 --folder-path private")]
    [InlineData("--auth pat --folder-id 42 --folder-id 43")]
    [InlineData("--auth pat --folder-id 42 --tenant private")]
    [InlineData("--auth pat --folder-id 42 --pat private")]
    [InlineData("--auth external --scope OR.Default --folder-id 42 --client-secret private")]
    [InlineData("--auth pat --folder-id 42 --page-size 101")]
    [InlineData("--auth pat --folder-id 42 --page-size 0")]
    [InlineData("--auth pat --folder-id 42 --page-size")]
    [InlineData("--auth pat --folder-id 9223372036854775808")]
    [InlineData("--auth pat --folder-id 0")]
    [InlineData("--auth pat --folder-key private")]
    [InlineData("--auth pat --folder-path 注文")]
    public async Task RejectsMissingAmbiguousOrSecretOptionsBeforeListing(string options)
    {
        var result = await RunAsync([.. Standalone, .. options.Split(' ')]);
        Assert.Equal(2, result.Exit);
        Assert.Null(result.Command);
        Assert.Empty(result.Output);
        Assert.Contains("super jobs", result.Error);
        Assert.DoesNotContain("private", result.Error);
    }

    [Theory]
    [InlineData("--deployment cloud --organization org")]
    [InlineData("--deployment suite --organization org --tenant tenant")]
    [InlineData("--deployment standalone --url http://orch.example")]
    [InlineData("--deployment standalone --url https://user:private@orch.example")]
    [InlineData("--deployment standalone --url https://orch.example?token=private")]
    [InlineData("--deployment standalone --url relative")]
    public async Task RequiresAnExplicitTrustedDeploymentShape(string options)
    {
        var result = await RunAsync(["jobs", .. options.Split(' '), "--auth", "pat", "--folder-id", "1"]);
        Assert.Equal(2, result.Exit);
        Assert.Null(result.Command);
        Assert.Empty(result.Output);
        Assert.DoesNotContain("private", result.Error);
    }

    [Fact]
    public async Task HelpAndCancellationDoNotListJobs()
    {
        var help = await RunAsync(["jobs", "--help"]);
        Assert.Equal(0, help.Exit);
        Assert.Contains("SUPER_ORCHESTRATOR_PAT", help.Output);
        Assert.Null(help.Command);
        var cancelled = await RunAsync(WithPat, token: new CancellationToken(true));
        Assert.Equal(2, cancelled.Exit);
        Assert.Null(cancelled.Command);
        Assert.Contains("cancelled", cancelled.Error);
    }

    [Fact]
    public async Task SafeClientErrorsRetainActionableDiagnostics()
    {
        var failure = OrchestratorException.InvalidResponse();
        var result = await RunAsync(WithPat, Task.FromException<JobList>(failure));
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Output);
        Assert.Equal(failure.Message, result.Error.Trim());
    }

    [Fact]
    public async Task TransportExceptionsNeverExposeCredentialsOrPartialOutput()
    {
        var failed = Task.FromException<JobList>(new HttpRequestException("private PAT", new Exception("client secret")));
        var result = await RunAsync(WithPat, failed);
        Assert.Equal(2, result.Exit);
        Assert.NotNull(result.Command);
        Assert.Empty(result.Output);
        Assert.Contains("Cannot list jobs", result.Error);
        Assert.DoesNotContain("private", result.Error);
        Assert.DoesNotContain("secret", result.Error);
    }

    private static async Task<(int Exit, string Output, string Error, JobsCommand? Command, CancellationToken Token)>
        RunAsync(string[] args, Task<JobList>? jobs = null, CancellationToken token = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        JobsCommand? observed = null;
        CancellationToken forwarded = default;
        int exit = await JobsCommand.RunAsync(args, output, error, token, (command, cancellation) =>
        {
            observed = command;
            forwarded = cancellation;
            return jobs ?? Task.FromResult(new JobList(0, []));
        });
        return (exit, output.ToString(), error.ToString(), observed, forwarded);
    }
}
