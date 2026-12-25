using System.Activities;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Shared;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>What a project allows, and that nothing leaves without it.</summary>
public sealed class PolicyTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";
    private const string Digest = "@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly McpTarget Remote = new("shop", Url: new("https://mcp.example.com/mcp"));

    private static McpTarget Local(string command, params string[] arguments) => new("local", Command: command, Arguments: arguments);

    [Theory, InlineData(false), InlineData(true)]
    public async Task AToolOutsideOfTheListFaultsBeforeARequest(bool http)
    {
        using var server = http ? Server.Http() : Server.Stdio();
        var job = new Job(server.Scope(new CallMcpTool { Tool = "fail", ArgumentsJson = """{"reason":"Dana Example"}""" }), server.Allow("echo", "Fail"));
        var error = await job.Fails<McpNotAllowedException>();
        Assert.Contains("'fail'", error.Message);
        Assert.DoesNotContain("tools/call", server.Methods);
        var record = Assert.Single(job.Records);
        Assert.Equal(("blocked", "fail", Job.Hash("""{"reason":"Dana Example"}""")),
            (Job.Field(record, Ai + "outcome"), Job.Field(record, "gen_ai.tool.name"), Job.Field(record, Ai + "input_hash")));
    }

    [Theory, InlineData(null), InlineData(""), InlineData("""{"servers":[]}"""), InlineData("""{"servers":[{"command":"dotnet","tools":["*"]}]}""")]
    public async Task AServerOutsideOfTheListDoesNotStart(string? allowed)
    {
        using var server = Server.Stdio();
        var error = await new Job(server.Scope(new CallMcpTool { Tool = "echo" }), allowed).Fails<McpNotAllowedException>();
        Assert.Contains(McpSettingKeys.AllowedServers, error.Message);
        Assert.DoesNotContain(Server.Program, error.Message);
        Assert.Empty(server.Received);
    }

    [Fact]
    public async Task ARemoteServerOutsideOfTheListGetsNoRequest()
    {
        using var server = Server.Http();
        await new Job(server.Scope(new ListMcpTools()), """{"servers":[{"url":"http://127.0.0.1/mcp","tools":["*"]}]}""").Fails<McpNotAllowedException>();
        Assert.Empty(server.Received);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"servers":[{}]}""")]
    [InlineData("""{"servers":[{"url":"shop"}]}""")]
    [InlineData("""{"servers":[{"url":"https://a.example","command":"npx"}]}""")]
    [InlineData("""{"servers":[{"url":"https://a.example","arguments":["x"]}]}""")]
    [InlineData("""{"servers":[{"url":"https://a.example","variables":["x"]}]}""")]
    [InlineData("""{"servers":[{"command":"npx","variables":"PATH"}]}""")]
    [InlineData("""{"servers":[{"command":"npx","tool":["x"]}]}""")]
    [InlineData("""{"servers":[{"command":"npx","tools":"x"}]}""")]
    [InlineData("""{"servers":[{"command":"npx","tools":[null]}]}""")]
    [InlineData("""{"servers":[{"command":""}]}""")]
    public void AMistakeInTheListAllowsNothing(string text)
    {
        Assert.Contains(McpSettingKeys.AllowedServers, Assert.Throws<McpException>(() => McpPolicy.Read(text)).Message);
        Assert.NotEmpty(McpPolicy.Validate(text));
    }

    [Theory, InlineData("NODE_OPTIONS"), InlineData("PATH"), InlineData("npm_config_registry")]
    public async Task AVariableOutsideOfTheListIsRefusedBeforeTheServerStarts(string name)
    {
        using var server = Server.With(["MODE"]);
        var scope = server.Scope(new ListMcpTools());
        scope.EnvironmentVariables = In(new Dictionary<string, string> { ["MODE"] = "test" });
        scope.SecretVariables = In(new Dictionary<string, System.Security.SecureString> { [name] = Job.Secret("synthetic") });
        var error = await new Job(scope, server.Allow()).Fails<McpNotAllowedException>();
        Assert.Contains($"environment variables {name}.", error.Message);
        Assert.DoesNotContain("synthetic", error.Message);
        Assert.Empty(server.Received);
    }

    [Fact]
    public void AnyEntryCanNameTheVariables()
    {
        var policy = McpPolicy.Read("""{"servers":[{"command":"npx","tools":["a"]},{"command":"npx","variables":["MODE","KEY"],"tools":["b"]}]}""");
        var target = Local("npx") with { Variables = ["MODE"] };
        policy.Demand(target);
        Assert.Equal((false, true), (policy.Allows(target, "a"), policy.Allows(target, "b")));
    }

    [Fact]
    public async Task ABrokenListStopsTheScope() =>
        Assert.Contains("is not valid", (await new Job(Server.Stdio().Scope(new ListMcpTools()), "{").Fails<McpException>()).Message);

    [Fact]
    public async Task TheScopeFailsClosedWhileSuperIsOff()
    {
        using var server = Server.Stdio();
        Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        try
        {
            var error = await new Job(server.Scope(new ListMcpTools()), server.Allow()).Fails<McpException>();
            Assert.Contains("SUPER_DISABLED", error.Message);
            Assert.Empty(server.Received);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }
    }

    [Theory]
    [InlineData("https://mcp.example.com/mcp", true)]
    [InlineData("https://MCP.example.com:443/mcp", true)]
    [InlineData("https://mcp.example.com/mcp/", false)]
    [InlineData("https://mcp.example.com/other", false)]
    [InlineData("https://mcp.example.com/mcp?tenant=2", false)]
    [InlineData("http://mcp.example.com/mcp", false)]
    [InlineData("https://mcp.example.com.evil.example/mcp", false)]
    public void AUrlMustMatchAsAWhole(string allowed, bool expected) =>
        Assert.Equal(expected, McpPolicy.Read(JsonSerializer.Serialize(new { servers = new[] { new { url = allowed, tools = new[] { "*" } } } })).Allows(Remote, "any"));

    [Theory]
    [InlineData("""["-y","server@1.2.3"]""", true)]
    [InlineData("""["-y","server@1.2.3","*"]""", true)]
    [InlineData("""["-y","*"]""", true)]
    [InlineData("""["-y"]""", false)]
    [InlineData("""["*","-y"]""", false)]
    [InlineData("""["-y","server@1.2.3","--root"]""", false)]
    [InlineData("""["-y","SERVER@1.2.3"]""", false)]
    public void TheArgumentsOfAProgramCount(string arguments, bool expected) => Assert.Equal(expected,
        McpPolicy.Read($"{{\"servers\":[{{\"command\":\"npx\",\"arguments\":{arguments},\"tools\":[\"read_*\"]}}]}}").Allows(Local("npx", "-y", "server@1.2.3"), "read_file"));

    [Theory]
    [InlineData("read_*", "read_file", true)]
    [InlineData("read_*", "Read_file", false)]
    [InlineData("read_file", "read_file", true)]
    [InlineData("read_file", "read_files", false)]
    [InlineData("*", "anything", true)]
    [InlineData("a*e", "ace", false)]
    public void AToolMatchesItsNameOrAPrefix(string allowed, string tool, bool expected) =>
        Assert.Equal(expected, McpPolicy.Read($"{{\"servers\":[{{\"command\":\"npx\",\"tools\":[\"{allowed}\"]}}]}}").Allows(Local("npx"), tool));

    [Fact]
    public void AServerWithoutToolsIsOpenForEverythingElse()
    {
        var policy = McpPolicy.Read("""{"servers":[{"url":"https://mcp.example.com/mcp"}]}""");
        policy.Demand(Remote);
        Assert.Throws<McpNotAllowedException>(() => policy.Demand(Remote, "echo"));
    }

    [Fact]
    public void AMessageShowsNoControlCharactersOfAToolName() =>
        Assert.Contains("'a?b'", Assert.Throws<McpNotAllowedException>(() => McpPolicy.Read(null).Demand(Remote, "a\nb")).Message);

    [Fact]
    public void AnAssetIsValidInStudio() => Assert.Empty(McpPolicy.Validate("asset:McpServers"));

    [Theory]
    [InlineData("npx", "-y server@1.2.3", false)]
    [InlineData("npx", "-y @scope/server@1.2.3-beta.1 --root /data", false)]
    [InlineData("npx", "-y server", true)]
    [InlineData("npx", "-y server@latest", true)]
    [InlineData("npx", "-y server@^1.2.3", true)]
    [InlineData("npx", "-y server@1.2", true)]
    [InlineData("npx", "-y @scope/server", true)]
    [InlineData("npx", "github:owner/server", true)]
    [InlineData("npx", "", true)]
    [InlineData("npx", "--package=server@1.2.3 run-it", false)]
    [InlineData("npx", "-p server run-it@1.2.3", true)]
    [InlineData("C:\\Program Files\\nodejs\\npx.cmd", "server", true)]
    [InlineData("/usr/local/bin/npx", "server", true)]
    [InlineData("cmd", "/c npx -y server", true)]
    [InlineData("cmd.exe", "/C npx -y server@1.2.3", false)]
    [InlineData("npm", "exec server", true)]
    [InlineData("npm", "start", false)]
    [InlineData("pnpm", "dlx server@1.2.3", false)]
    [InlineData("uvx", "mcp-server-git==2026.1.14", false)]
    [InlineData("uvx", "mcp-server-git@2026.1.14", false)]
    [InlineData("uvx", "mcp-server-git", true)]
    [InlineData("uvx", "--from mcp-server-git==2026.1.14 git-server", false)]
    [InlineData("uvx", "--from git+https://example.com/x git-server", true)]
    [InlineData("uvx", "--with extra mcp-server-git==2026.1.14", true)]
    [InlineData("uv", "tool run mcp-server-git", true)]
    [InlineData("uv", "run server.py", false)]
    [InlineData("pipx", "run server==1.2.3", false)]
    [InlineData("dnx", "Example.Server@1.2.3 --yes", false)]
    [InlineData("dnx", "Example.Server --version 1.2.3 --yes", false)]
    [InlineData("dnx", "Example.Server --yes", true)]
    [InlineData("dotnet", "tool exec Example.Server", true)]
    [InlineData("dotnet", "server.dll", false)]
    [InlineData("docker", "run -i --rm mcp/git", true)]
    [InlineData("docker", "run -i --rm mcp/git:1.2.3", true)]
    [InlineData("docker", "run -i --rm mcp/git@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", false)]
    [InlineData("node", "server.js", false)]
    // An added package says nothing about the one that runs.
    [InlineData("uvx", "--with httpx==0.27.0 example-server", true)]
    [InlineData("uvx", "--with httpx==0.27.0 example-server==1.2.3", false)]
    [InlineData("uvx", "--with httpx==0.27.0,extra example-server==1.2.3", true)]
    [InlineData("uvx", "-w extra --from example-server==1.2.3 serve", true)]
    [InlineData("uv", "tool run --with httpx==0.27.0 example-server", true)]
    [InlineData("pipx", "run --with httpx==0.27.0 example-server", true)]
    [InlineData("uv", "run --with example-server server.py", true)]
    [InlineData("uv", "run --with example-server==1.2.3 server.py", false)]
    [InlineData("uv", "--directory /opt/server run server.py", false)]
    [InlineData("uvx", "--python 3.12 example-server==1.2", false)]
    [InlineData("uvx", "--python 3.12 example-server", true)]
    [InlineData("uvx", "example-server[cli]==1.2.*", true)]
    // Options can stand before the word that makes a launcher.
    [InlineData("npm", "--yes exec example-server", true)]
    [InlineData("npm", "-y x example-server", true)]
    [InlineData("npm", "--yes exec -- example-server@1.2.3", false)]
    [InlineData("npm", "--silent start", false)]
    // The package can also stand there, and npm installs all of them.
    [InlineData("npm", "--package=example-server exec --package=other@1.2.3 -- example-server", true)]
    [InlineData("npm", "--package example-server exec --package other@1.2.3 -- example-server", true)]
    [InlineData("npm", "--package=example-server@1.2.3 exec --package=other@1.2.3 -- example-server", false)]
    [InlineData("npm", "--package=other@1.2.3 exec --package=example-server -- example-server", true)]
    [InlineData("npm", "--package exec example-server@1.2.3", true)]
    [InlineData("pnpm", "--package=example-server@1.2.3 dlx example-server", false)]
    [InlineData("pnpm", "--package=example-server dlx example-server", true)]
    [InlineData("pnpm", "--package=example-server@1.2.3 --package=other dlx example-server", true)]
    [InlineData("cmd", "/c pnpm --package=example-server dlx example-server", true)]
    [InlineData("uv", "--quiet tool run example-server", true)]
    [InlineData("uv", "tool --quiet run example-server", true)]
    [InlineData("uv", "--quiet tool run example-server==1.2.3", false)]
    [InlineData("pnpm", "--silent dlx example-server", true)]
    [InlineData("docker", "--log-level error run example/server:latest", true)]
    [InlineData("docker", "container run example/server:latest", true)]
    [InlineData("podman", "container run example/server:latest", true)]
    [InlineData("docker", "--log-level error run example/server@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", false)]
    [InlineData("dotnet", "--roll-forward Major server.dll", false)]
    [InlineData("dotnet", "server.dll dnx Example.Server", false)]
    [InlineData("dnx", "--version 1.2.3 Example.Server", false)]
    [InlineData("dnx", "Example.Server -- --version 1.2.3", true)]
    [InlineData("cmd", "/d /c npx example-server", true)]
    [InlineData("cmd", "/d /s /c npx example-server@1.2.3", false)]
    [InlineData("cmd", "/d/c npx example-server", true)]
    [InlineData("cmd", "/cnpx example-server", true)]
    [InlineData("cmd", "/c server.cmd", false)]
    [InlineData("cmd", "/d", false)]
    public void ALauncherNeedsAnExactVersion(string command, string arguments, bool unpinned) =>
        Assert.Equal(unpinned ? PackageProblem.Unpinned : null, Check(command, arguments));

    private static PackageProblem? Check(string command, string arguments) =>
        PackageLauncher.Check(command, arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    [Theory]
    [InlineData("run example/server" + Digest)]
    [InlineData("run example/server:1.2.3" + Digest + " --root /data")]
    [InlineData("run -i --rm -e MODE=test -v /data:/data --name server --network none example/server" + Digest)]
    [InlineData("run --rm=true --name=server --unknown=value example/server" + Digest)]
    // Short options can be joined, and the last one can have its value behind it.
    [InlineData("run -it example/server" + Digest)]
    [InlineData("run -itv /data:/data -eMODE=test -p=80:80 example/server" + Digest)]
    [InlineData("run -i -- example/server" + Digest)]
    [InlineData("--context remote run -i example/server" + Digest)]
    public void AnImageNeedsItsDigest(string arguments)
    {
        foreach (var program in new[] { "docker", "podman" })
        {
            Assert.Null(Check(program, arguments));
            Assert.Null(Check(program, "container " + arguments[arguments.IndexOf("run")..]));
            Assert.Equal(PackageProblem.Unpinned, Check(program, arguments.Replace(Digest, "")));
        }
    }

    [Theory]
    // Behind the image, the digest is an argument of the program inside.
    [InlineData("run alpine:latest echo other" + Digest)]
    [InlineData("run -i --rm alpine other" + Digest)]
    [InlineData("run -- alpine other" + Digest)]
    // As the value of an option it says nothing about the image.
    [InlineData("run -e BASE=other" + Digest + " alpine")]
    [InlineData("run -eBASE=other" + Digest + " alpine")]
    [InlineData("run -ite BASE=other" + Digest + " alpine")]
    [InlineData("run --env BASE=other" + Digest + " alpine")]
    [InlineData("run --env=BASE=other" + Digest + " alpine")]
    [InlineData("run --unknown=other" + Digest + " alpine")]
    [InlineData("run -l other" + Digest)]
    [InlineData("--log-level error run --label other" + Digest + " alpine")]
    // Not a digest of an image.
    [InlineData("run alpine" + Digest + "0")]
    [InlineData("run " + Digest)]
    [InlineData("run")]
    public void ADigestInAWrongPlaceDoesNotPinTheImage(string arguments)
    {
        foreach (var program in new[] { "docker", "podman" })
        {
            Assert.Equal(PackageProblem.Unpinned, Check(program, arguments));
            Assert.Equal(PackageProblem.Unpinned, Check("cmd", $"/c {program} {arguments}"));
            Assert.Equal(PackageProblem.Unpinned, PackageLauncher.Check("cmd", ["/c", $"{program} {arguments}"]));
        }
    }

    [Theory]
    [InlineData("docker", "run --unknown other" + Digest + " alpine")]
    [InlineData("docker", "run --unknown example/server" + Digest)]
    [InlineData("podman", "run -iX other" + Digest + " alpine")]
    [InlineData("podman", "run -Xother" + Digest + " alpine")]
    [InlineData("npx", "--unknown other@1.2.3 example-server")]
    [InlineData("npx", "-c example-server other@1.2.3")]
    [InlineData("npx", "-p other@1.2.3 --unknown value -p example-server serve")]
    [InlineData("uvx", "--unknown other==1.2.3 example-server")]
    [InlineData("uv", "run --unknown value --with example-server server.py")]
    [InlineData("dnx", "--unknown Other@1.2.3 Example.Server")]
    [InlineData("cmd", "/c npx --unknown other@1.2.3 example-server")]
    public void AnUnknownOptionBeforeThePackageIsNotClear(string command, string arguments)
    {
        Assert.Equal(PackageProblem.Unclear, Check(command, arguments));
        // With its value in one argument, the package is clear again.
        Assert.NotEqual(PackageProblem.Unclear, Check(command, arguments.Replace("--unknown ", "--unknown=").Replace("-iX ", "-ie").Replace("-X", "-e").Replace("-c ", "--call=")));
    }

    [Theory]
    // A version in the value of another option.
    [InlineData("npx", "--node-options other@1.2.3 example-server", true)]
    [InlineData("npx", "--loglevel silent example-server@1.2.3", false)]
    [InlineData("npx", "-yq example-server@1.2.3", false)]
    [InlineData("npx", "-p=example-server@1.2.3 serve", false)]
    [InlineData("npx", "-y --silent -- example-server@1.2.3", false)]
    [InlineData("uvx", "-P other==1.2.3 example-server", true)]
    [InlineData("uvx", "--upgrade-package other==1.2.3 example-server==1.2.3", false)]
    [InlineData("uvx", "-qp3.12 --isolated example-server==1.2.3", false)]
    [InlineData("uv", "run --extra cli --with example-server server.py", true)]
    [InlineData("uv", "run --unknown server.py", false)]
    [InlineData("uv", "run server.py --with example-server", false)]
    [InlineData("dnx", "Example.Server@1.2.3 --unknown value", false)]
    [InlineData("npx.cmd ", "example-server", true)]
    public void AVersionInAWrongPlaceDoesNotPinThePackage(string command, string arguments, bool unpinned) =>
        Assert.Equal(unpinned ? PackageProblem.Unpinned : null, Check(command, arguments));

    [Theory, InlineData("npx -y example-server", true), InlineData("npx -y example-server@1.2.3", false), InlineData("\"npx\" example-server", true)]
    public void AWholeCommandLineForCmdIsReadToo(string line, bool unpinned) => Assert.Equal(unpinned ? PackageProblem.Unpinned : null, PackageLauncher.Check("cmd.exe", ["/c", line]));

    [Fact]
    public void CmdCanStartAProgramWithSpacesInItsPath()
    {
        const string npx = "C:\\Program Files\\nodejs\\npx.cmd";
        Assert.Equal(PackageProblem.Unpinned, PackageLauncher.Check("cmd", ["/c", npx, "example-server"]));
        Assert.Null(PackageLauncher.Check("cmd", ["/c", npx, "example-server@1.2.3"]));
        // An argument with a space stays one argument.
        Assert.Null(PackageLauncher.Check("cmd", ["/c", "docker", "run", "-v", "C:\\My Data:/data", "example/server" + Digest]));
        Assert.Equal(PackageProblem.Unpinned, PackageLauncher.Check("cmd", ["/c", "docker", "run", "-e", "A=b other" + Digest, "alpine"]));
    }

    [Fact]
    public async Task AnUnpinnedPackageNeedsAnOptOut()
    {
        var scope = new McpClientScope
        {
            Command = "npx", Arguments = In(new[] { "super-activities-does-not-exist" }), Body = new() { Handler = new ListMcpTools() },
            // It does not exist, so nothing starts and nothing is downloaded.
            WorkingFolder = Path.Combine(Path.GetTempPath(), "super-mcp-missing")
        };
        const string allowed = """{"servers":[{"command":"npx","arguments":["super-activities-does-not-exist"]}]}""";
        Assert.Contains("exact version", (await new Job(scope, allowed).Fails<McpException>()).Message);
        scope.AllowUnpinnedPackage = true;
        Assert.DoesNotContain("exact version", (await new Job(scope, allowed).Fails<McpConnectionException>()).Message);
    }

    [Fact]
    public async Task AnUnclearImageSaysHowToWriteTheOption()
    {
        var scope = new McpClientScope
        {
            Command = "docker", Arguments = In(new[] { "run", "--synthetic", "other" + Digest, "super-activities-does-not-exist" }),
            Body = new() { Handler = new ListMcpTools() }, WorkingFolder = Path.Combine(Path.GetTempPath(), "super-mcp-missing")
        };
        const string allowed = """{"servers":[{"command":"docker","arguments":["run","*"]}]}""";
        var error = await new Job(scope, allowed).Fails<McpException>();
        Assert.Contains("--option=value", error.Message);
        Assert.DoesNotContain("synthetic", error.Message);
        scope.AllowUnpinnedPackage = true;
        Assert.DoesNotContain("--option=value", (await new Job(scope, allowed).Fails<McpConnectionException>()).Message);
    }

    /// <summary>Two lists together must allow what each of them allows alone, for servers, arguments, variables and tools.</summary>
    [Fact]
    public void ANarrowedListAllowsExactlyWhatBothListsAllow()
    {
        var random = new Random(49);
        string[] arguments = ["-y", "a", "*"], variables = ["KEY", "MODE"], tools = ["*", "a", "a*", "ab", "ab*", "b"];
        string[] Some(string[] from, int most) => [.. Enumerable.Range(0, random.Next(most + 1)).Select(_ => from[random.Next(from.Length)])];
        object Entry() => random.Next(4) == 0
            ? new { url = random.Next(2) == 0 ? "https://mcp.example.com/mcp" : "https://b.example/", tools = Some(tools, 3) }
            : new { command = random.Next(4) == 0 ? "uvx" : "npx", arguments = Some(arguments, 3), variables = Some(variables, 2), tools = Some(tools, 3) };
        string List() => JsonSerializer.Serialize(new { servers = Enumerable.Range(0, random.Next(4)).Select(_ => Entry()) });
        McpTarget Target() => random.Next(4) == 0 ? Remote : Local("npx", Some(["-y", "a", "b"], 3)) with { Variables = Some(variables, 2) };
        int both = 0;
        for (int round = 0; round < 20_000; round++)
        {
            string own = List(), rule = List();
            using var policy = JsonDocument.Parse(rule);
            var narrowed = McpServerList.Narrow(policy.RootElement, own);
            var (first, second, result) = (McpPolicy.Read(own), McpPolicy.Read(rule), McpPolicy.Read(narrowed.Text));
            for (int probe = 0; probe < 5; probe++)
            {
                var target = Target();
                string tool = new[] { "a", "ab", "abc", "b", "c" }[random.Next(5)];
                bool expected = first.Allows(target, tool) && second.Allows(target, tool);
                if (expected) both++;
                Assert.True(expected == result.Allows(target, tool), $"{own} and {rule} became {narrowed.Text}. {target} {string.Join(' ', target.Arguments ?? [])} {tool}");
                if (!narrowed.Overrides) Assert.Equal(first.Allows(target, tool), result.Allows(target, tool));
                bool Starts(McpPolicy list) => Record.Exception(() => list.Demand(target)) == null;
                Assert.Equal(Starts(first) && Starts(second), Starts(result));
            }
        }
        Assert.InRange(both, 100, 100_000);
    }

    [Fact]
    public async Task ASignedPolicyNarrowsTheListOfTheProjectAndSaysSo()
    {
        using var server = Server.Stdio();
        using var fixture = new PolicyFixture();
        using var allowed = JsonDocument.Parse(server.Allow("echo"));
        fixture.Publish(new Dictionary<string, object> { [McpSettingKeys.AllowedServers] = allowed.RootElement });
        fixture.UseMachine();
        var job = new Job(server.Scope(new CallMcpTool { Tool = "fail", ArgumentsJson = """{"reason":"x"}""" }), server.Allow("*"));
        Assert.Contains("signed policy", (await job.Fails<McpNotAllowedException>()).Message);
        Assert.DoesNotContain("tools/call", server.Methods);
        Assert.Contains(job.Log, line => line.Contains("SUPER-D038") && line.Contains(McpSettingKeys.AllowedServers));
        await new Job(server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"a"}""" }), server.Allow("*")).Succeeds();
        // The policy is no permission. The project still has to name the server.
        await new Job(server.Scope(new ListMcpTools()), null).Fails<McpNotAllowedException>();
    }

    [Fact]
    public async Task WithoutTheRequiredPolicyNoServerStarts()
    {
        using var server = Server.Stdio();
        using var fixture = new PolicyFixture();
        fixture.Machine["Super.Policy.FailMode"] = "Closed";
        fixture.UseMachine();
        var error = await new Job(server.Scope(new ListMcpTools()), server.Allow(), initialize: false).Fails<McpException>();
        Assert.Contains("no valid signed policy", error.Message);
        Assert.Empty(server.Received);
    }
}
