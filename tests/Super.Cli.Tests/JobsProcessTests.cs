using System.Diagnostics;
using System.Text.Json;
using Super.Extensions.Tests;
using Xunit;

namespace Super.Cli.Tests;

public sealed class JobsProcessTests
{
    private const string Secret = "client-secret-sentinel";
    private const string Token = "access-token-sentinel";
    private const string Personal = "pat-sentinel";
    private const string Private = Secret + " " + Token + " " + Personal;
    private const string First = """
        {"@odata.count":2,"value":[{"Id":55,"Key":"4899688c-af73-4e98-9b21-4dbbec31d0ac","State":"Successful"}]}
        """;

    [Theory]
    [InlineData("cloud", true, false)]
    [InlineData("suite", true, false)]
    [InlineData("standalone", true, false)]
    [InlineData("cloud", false, true)]
    [InlineData("standalone", false, false)]
    public async Task RealCommandUsesTheChosenIdentityAndNeverPrintsAPartialListing(string deployment, bool external, bool denied)
    {
        var replies = new List<(int, string)>();
        if (external) replies.Add((200, $$"""{"access_token":"{{Token}}","expires_in":3600}"""));
        replies.Add((200, First));
        replies.Add(denied ? (403, Private) : (200, $$"""
            {"@odata.count":2,"value":[{"Id":56,"Key":"7d04142c-6e63-447b-86a3-4dcc62ab5b53","State":"{{Private}}","Info":"{{Private}}"}]}
            """));
        var responses = new OutboundTestServer.Replies(replies.ToArray());
        await using var server = new OutboundTestServer { Reply = responses.Send };
        var standalone = deployment == "standalone";
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                typeof(Program).Assembly.Location, "jobs", "--deployment", deployment, "--url",
                standalone ? server.Endpoint.AbsoluteUri : server.Endpoint.GetLeftPart(UriPartial.Authority),
                "--folder-id", "5", "--page-size", "1", "--auth", external ? "external" : "pat"
            }
        };
        if (!standalone)
            foreach (var arg in new[] { "--organization", "org", "--tenant", "test" }) start.ArgumentList.Add(arg);
        if (external)
        {
            start.ArgumentList.Add("--scope");
            start.ArgumentList.Add("OR.Default");
        }
        // The first TLS connection of a busy Windows runner can take more than ten seconds. This test is not about limits.
        start.Environment["SUPER_EXTENSIONS_OUTBOUND_HTTP"] =
            JsonSerializer.Serialize(new { caBundle = server.Bundle, proxyMode = "none", connectTimeoutMs = 60_000, requestTimeoutMs = 60_000 });
        start.Environment["SUPER_ORCHESTRATOR_CLIENT_ID"] = "app";
        start.Environment["SUPER_ORCHESTRATOR_CLIENT_SECRET"] = Secret;
        start.Environment["SUPER_ORCHESTRATOR_PAT"] = Personal;
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var process = Process.Start(start)!;
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(guard.Token);
            var stderr = process.StandardError.ReadToEndAsync(guard.Token);
            await process.WaitForExitAsync(guard.Token);
            var output = await stdout;
            var error = await stderr;
            foreach (var marker in Private.Split(' ')) Assert.DoesNotContain(marker, output + error);
            Assert.Equal(denied ? 2 : 0, process.ExitCode);
            if (denied)
            {
                Assert.Empty(output);
                Assert.Contains("403", error);
            }
            else
            {
                Assert.Empty(error);
                using var result = JsonDocument.Parse(output);
                Assert.Equal(2, result.RootElement.GetProperty("count").GetInt64());
                var jobs = result.RootElement.GetProperty("jobs");
                Assert.Equal(55, jobs[0].GetProperty("id").GetInt64());
                Assert.Equal("Unknown", jobs[1].GetProperty("state").GetString());
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        Assert.Equal(replies.Count, responses.Requests.Count);
        if (external)
        {
            var grant = responses.Requests[0];
            Assert.StartsWith(standalone ? "POST /probe/identity/connect/token " : "POST /org/identity_/connect/token ",
                grant.Headers[0]);
            Assert.Contains("client_secret=" + Secret, grant.Body);
        }
        var root = standalone ? "/probe/" : "/org/test/orchestrator_/";
        var reads = responses.Requests.TakeLast(2).ToArray();
        for (int page = 0; page < 2; page++)
        {
            var headers = reads[page].Headers;
            Assert.StartsWith("GET " + root + "odata/Jobs?", headers[0]);
            Assert.Contains("$skip=" + page, headers[0]);
            Assert.Contains("Authorization: Bearer " + (external ? Token : Personal), headers);
            Assert.Contains("X-UIPATH-OrganizationUnitId: 5", headers);
        }
    }
}
