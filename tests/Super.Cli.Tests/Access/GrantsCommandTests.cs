using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Super.Cli.Access;
using Super.Extensions.Core.Tests;
using Super.Extensions.Tests;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Cli.Tests.Access;

public sealed class GrantsCommandTests : IDisposable
{
    private const string Folders = """{"@odata.count":2,"value":[{"Id":1,"FullyQualifiedName":"Orders"},{"Id":2,"FullyQualifiedName":"Finance"}]}""";
    private const string Accounts = """
        {"@odata.count":2,"value":[{"Id":1,"UserEntity":{"Id":5,"UserName":"robot-b","Type":"DirectoryRobot"},"Roles":[{"Name":"Reader"},{"Name":"Automation User"}]},
        {"Id":2,"UserEntity":{"Id":6,"UserName":"robot-a","Type":"DirectoryRobot"},"Roles":[{"Name":"Automation User"}]}]}
        """;
    private const string Assets = """
        {"@odata.count":2,"value":[{"Id":1,"Name":"Portal","ValueType":"Credential","ValueScope":"Global","HasDefaultValue":true},
        {"Id":2,"Name":"Own","ValueType":"Text","ValueScope":"PerRobot","HasDefaultValue":false}]}
        """;
    private const string Owners = """{"@odata.count":1,"value":[{"Id":2,"UserValues":[{"UserId":6},{"UserId":77}]}]}""";

    private readonly string _folder = Directory.CreateTempSubdirectory("super-grants-").FullName;
    private string File => Path.Combine(_folder, "grants.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // One tenant with two folders. The status of a request for the folder 2 can be set.
    private static Task<HttpResponseMessage> Tenant(Request request, string refused = "", int status = 403)
    {
        string url = Uri.UnescapeDataString(request.Uri.AbsoluteUri);
        if (url.Contains("/odata/Folders?", StringComparison.Ordinal)) return Task.FromResult(refused == "Folders" ? OrchestratorFixture.Json(Secret, status) : OrchestratorFixture.Json(Folders));
        string part = url.Contains("GetUsersForFolder", StringComparison.Ordinal) ? "accounts" : url.Contains("$expand", StringComparison.Ordinal) ? "owners" : "assets";
        if (part == refused && request.Folders.Single().EndsWith("=2", StringComparison.Ordinal)) return Task.FromResult(OrchestratorFixture.Json(Secret, status));
        return Task.FromResult(OrchestratorFixture.Json(part switch { "accounts" => Accounts, "owners" => Owners, _ => Assets }));
    }

    private async Task<(int Code, string Output, string Error)> Run(OrchestratorFixture wire, CancellationToken token = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AccessCommand.RunAsync(["access", "grants", "--deployment", "cloud", "--organization", "acme", "--tenant", "ops", "--auth", "pat", "--output", File],
            output, error, token, new Clock(), (deployment, scope) => wire.Bind(scope, tenant: deployment));
        Assert.DoesNotContain(Secret, output.ToString() + error);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, 31, 10, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task TheFileListsEachFolderWithItsAccountsAndAssets()
    {
        using var wire = new OrchestratorFixture { Reply = (request, _) => Tenant(request) };
        Assert.Equal((0, "Read 2 folders.", ""), await Run(wire) is var (code, output, error) ? (code, output.Trim(), error) : default);
        var grants = await Grants.LoadAsync(File, default);
        Assert.Equal("2026-03-31T10:00:00Z", grants.Collected);
        Assert.Equal(["Finance", "Orders"], grants.Folders.Select(folder => folder.Path));
        var folder = grants.Folders[0];
        Assert.Empty(folder.Unread);
        Assert.Equal(["robot-a", "robot-b"], folder.Accounts.Select(account => account.Name));
        Assert.Equal(["Automation User", "Reader"], folder.Accounts[1].Roles);
        // The other owner has a value but no access to the folder.
        Assert.Equal(["robot-a"], folder.Assets.Single(asset => asset.Name == "Own").Accounts);
        Assert.Null(folder.Assets.Single(asset => asset.Name == "Portal").Accounts);
        Assert.All(wire.Sent, request => Assert.Equal("GET", request.Method));
        Assert.Equal(2, (await Run(wire)).Code);
    }

    [Theory]
    [InlineData("accounts", "accounts")]
    [InlineData("assets", "assets")]
    [InlineData("owners", "accountAssets")]
    public async Task ARefusedListIsNamedInTheFile(string refused, string list)
    {
        using var wire = new OrchestratorFixture { Reply = (request, _) => Tenant(request, refused) };
        var (code, output, _) = await Run(wire);
        Assert.Equal(3, code);
        Assert.Contains("1 folders could not be read completely", output);
        var grants = await Grants.LoadAsync(File, default);
        Assert.Equal([list], grants.Folders[0].Unread);
        Assert.Empty(grants.Folders[1].Unread);
        if (refused == "owners") Assert.Equal(["Portal"], grants.Folders[0].Assets.Select(asset => asset.Name));
    }

    [Fact]
    public async Task AnAccountWithoutATypeIsNotTakenForARobot()
    {
        // The example for this request in the API guide of UiPath.
        const string documented = """
            {"@odata.count":2,"value":[{"Id":52454,"UserEntity":{"UserName":"admin","IsInherited":true,"Id":52454},"Roles":[{"Origin":"Assigned","Name":"Administrator","Id":13}]},
            {"Id":58571,"UserEntity":{"UserName":"Petrix","IsInherited":false,"Id":58571},"Roles":[{"Origin":"Assigned","Name":"Test","Id":25}]}]}
            """;
        using var wire = new OrchestratorFixture { Reply = (request, _) => request.Uri.AbsoluteUri.Contains("GetUsersForFolder", StringComparison.Ordinal)
            ? Task.FromResult(OrchestratorFixture.Json(documented)) : Tenant(request) };
        var (code, output, _) = await Run(wire);
        Assert.Equal(3, code);
        Assert.Contains("2 folders could not be read completely", output);
        var grants = await Grants.LoadAsync(File, default);
        Assert.All(grants.Folders, folder => Assert.Equal(["accountTypes"], folder.Unread));
        Assert.All(grants.Folders[0].Accounts, account => Assert.Equal((GrantedAccount.UnknownType, false), (account.Type, account.IsRobot)));
        var log = new UsageLog(new(new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), 90), (_, user) => user);
        Assert.Empty(new AccessReview(log, grants).Entitlements);
    }

    [Theory]
    [InlineData("Folders", 403)]
    [InlineData("accounts", 401)]
    public async Task WithoutFoldersOrASignInThereIsNoFile(string refused, int status)
    {
        using var wire = new OrchestratorFixture { Reply = (request, _) => Tenant(request, refused, status) };
        var (code, _, error) = await Run(wire);
        Assert.Equal(2, code);
        Assert.Contains(status.ToString(), error);
        Assert.False(System.IO.File.Exists(File));
    }

    [Fact]
    public async Task ACancelledCollectionWritesNothing()
    {
        using var stop = new CancellationTokenSource();
        using var wire = new OrchestratorFixture { Reply = (request, _) => { if (request.Folders.Length != 0) stop.Cancel(); return Tenant(request); } };
        Assert.Equal((2, "", "Cancelled."), await Run(wire, stop.Token) is var (code, output, error) ? (code, output, error.Trim()) : default);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task TheInstalledCommandCollectsOverHttps()
    {
        var replies = new OutboundTestServer.Replies((200, """{"@odata.count":1,"value":[{"Id":2,"FullyQualifiedName":"Finance"}]}"""), (200, Accounts), (200, Assets), (200, Owners));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { typeof(Program).Assembly.Location, "access", "grants", "--deployment", "standalone", "--url", server.Endpoint.AbsoluteUri, "--auth", "pat", "--output", File }
        };
        start.Environment["SUPER_EXTENSIONS_OUTBOUND_HTTP"] = JsonSerializer.Serialize(new { caBundle = server.Bundle, proxyMode = "none", requestTimeoutMs = 10000 });
        start.Environment["SUPER_ORCHESTRATOR_PAT"] = Personal;
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(guard.Token);
            var error = process.StandardError.ReadToEndAsync(guard.Token);
            await process.WaitForExitAsync(guard.Token);
            Assert.Equal((0, "Read 1 folders.", ""), (process.ExitCode, (await output).Trim(), await error));
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }
        Assert.True((await Grants.LoadAsync(File, default)).Complete);
        Assert.DoesNotContain(Personal, await System.IO.File.ReadAllTextAsync(File));
    }
}
