using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Super.Cli.Sbom;
using Xunit;

namespace Super.Cli.Tests;

public sealed class SbomCommandTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super inventory ");
    private string Input => Path.Combine(_root.FullName, "project.json");
    private string Feed => Directory.CreateDirectory(Path.Combine(_root.FullName, "Local packages")).FullName;
    private const string Time = "2026-03-04T05:06:07Z";

    [Fact]
    public void ExposesDefaultsAndAcceptsExplicitRestoreOptions()
    {
        var defaults = SbomCommand.Parse(["sbom", "."]);
        Assert.Null(defaults.Offline);
        Assert.Null(defaults.Cache);
        Assert.False(defaults.VerifySignatures);
        Assert.Equal(BomFormat.CycloneDx16, defaults.Format);
        var command = SbomCommand.Parse(["sbom", Input, "--cache", "packages", "--configfile", "nuget.config",
            "--timestamp", Time, "--format", "cyclonedx-1.7", "--rid", "linux-arm64", "--verify-signatures"]);
        Assert.Equal(BomFormat.CycloneDx17, command.Format);
        Assert.Equal(Path.GetFullPath("packages"), command.Cache);
        Assert.Equal(Path.GetFullPath("nuget.config"), command.ConfigFile);
        Assert.Equal("linux-arm64", command.Runtime);
        Assert.True(command.VerifySignatures);
        Assert.Equal(TimeSpan.Zero, command.Timestamp.Offset);
    }

    [Theory]
    [InlineData("sbom")]
    [InlineData("sbom x --output")]
    [InlineData("sbom x --output a --output b")]
    [InlineData("sbom x --format unknown")]
    [InlineData("sbom x --offline x --configfile c")]
    [InlineData("sbom x --verify-signatures --verify-signatures")]
    [InlineData("sbom x --timestamp 2026-12-01")]
    [InlineData("sbom x --timestamp 2026-12-01T10:20:30")]
    [InlineData("sbom x --rid --verify-signatures")]
    [InlineData("sbom x y")]
    public async Task BadOptionsNeverStartRestore(string args)
    {
        var result = await Run(args.Split(' '));
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Output);
        Assert.Contains("super sbom", result.Error);
    }

    [Fact]
    public async Task HelpAndCancellationDoNotStartTheSdk()
    {
        var help = await Run("sbom", "--help");
        Assert.Equal(0, help.Code);
        Assert.Contains("spdx-2.3", help.Output);
        Assert.Contains("super sbom", Program.Usage);
        using var errors = new StringWriter();
        Assert.Equal(2, await SbomCommand.RunAsync(["sbom", Input], TextWriter.Null, errors, new CancellationToken(true)));
        Assert.Contains("cancelled", errors.ToString());
    }

    [Theory]
    [InlineData("Portable", null, "net8.0", "linux-x64")]
    [InlineData("Portable", "net6.0", "net6.0", "osx-arm64")]
    [InlineData("Windows", "net10.0", "net10.0-windows", "win-x64")]
    [InlineData("Legacy", null, "net461", "win-x86")]
    public void ParsesRuntimeAndPreservesNuGetRanges(string platform, string? tfm, string expected, string rid)
    {
        var parsed = Automation.Parse(Project(new() { ["A"] = "[1.2.3]", ["B"] = "2.0.0", ["C"] = "[1.0, 3.0)" },
            platform, tfm), rid);
        Assert.Equal(expected, parsed.Framework);
        Assert.Equal(rid, parsed.Runtime);
        Assert.Equal("[1.2.3]", parsed.Packages["a"]);
        Assert.Equal("2.0.0", parsed.Packages["B"]);
        Assert.Equal("[1.0, 3.0)", parsed.Packages["C"]);
    }

    [Theory]
    [InlineData("""{"A":"[1]","a":"[1]"}""")]
    [InlineData("""{"A":"[1]","A":"[2]"}""")]
    [InlineData("""{"A":1}""")]
    [InlineData("""{"../../Bad":"1.0"}""")]
    [InlineData("""{"B;C":"1.0"}""")]
    [InlineData("""{"A":"$(Version)"}""")]
    [InlineData("""{"A":"%241"}""")]
    public void MalformedDependenciesAreRejectedBeforeSdkInvocation(string dependencies)
    {
        string input = Project([]).Replace("\"dependencies\":{}", "\"dependencies\":" + dependencies);
        var error = Record.Exception(() => Automation.Parse(input, null));
        Assert.True(error is JsonException or InvalidDataException);
    }

    [Fact]
    public void UsesPackedFrameworkHintAndRejectsAnIncompatibleTarget()
    {
        Assert.Equal("net6.0", Automation.Parse(Project([]), null, "net6.0").Framework);
        const string windows = "net8.0-windows10.0.19041.0";
        Assert.Equal(windows, Automation.Parse(Project([], "Windows"), "win-x64", windows).Framework);
        Assert.Throws<InvalidDataException>(() => Automation.Parse(Project([]), null, windows));
        Assert.Throws<InvalidDataException>(() => Automation.Parse(Project([], "Portable", "net10.0"), null, "net6.0"));
        Assert.Throws<InvalidDataException>(() => Automation.Parse(Project([], "Windows"), "linux-x64"));
        Assert.Throws<InvalidDataException>(() => Automation.Parse(Project([], "Portable", "future"), null));
        Assert.Throws<InvalidDataException>(() => Automation.Parse(Project([]), "$(Runtime)"));
    }

    [Theory]
    [InlineData("1", "1.0.0")]
    [InlineData("1.0", "1.0.0")]
    [InlineData("1.02.3.0-beta.21+build", "1.2.3-beta.21")]
    [InlineData("1.0.0.4", "1.0.0.4")]
    public void NormalizesNuspecVersions(string raw, string expected) => Assert.Equal(expected, NuGetRestore.Normalize(raw));

    [Fact]
    public async Task StrictPinsAndLowestRangesProduceTheSameGraphFromFolderAndFile()
    {
        Package("Leaf", "1.1.0");
        Package("Leaf", "1.5.0");
        Package("Parent", "1.0.0", """<dependency id="Leaf" version="1.0.0"/>""");
        Package("Parent", "2.0.0");
        File.WriteAllText(Input, Project(new() { ["Parent"] = "[1.0.0]" }));
        File.WriteAllText(Path.Combine(_root.FullName, "Directory.Build.targets"), "This must never be imported.");
        string file = Path.Combine(_root.FullName, "report.json");
        var first = await Run("sbom", _root.FullName, "--timestamp", Time, "--offline", Feed);
        Assert.True(first.Code == 0, first.Error);
        var second = await Run("sbom", Input, "--offline", Feed, "--output", file, "--timestamp", Time);
        Assert.True(second.Code == 0, second.Error);
        Assert.Empty(second.Output);
        Assert.Equal(Encoding.UTF8.GetBytes(first.Output), File.ReadAllBytes(file));
        using var document = JsonDocument.Parse(first.Output);
        var root = document.RootElement;
        var packages = root.GetProperty("components").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "library");
        Assert.Equal(["pkg:nuget/Leaf@1.1.0", "pkg:nuget/Parent@1.0.0"], packages.Select(x => x.GetProperty("purl").GetString()));
        Assert.Contains(root.GetProperty("dependencies").EnumerateArray(),
            x => x.GetProperty("ref").GetString() == "pkg:nuget/Parent@1.0.0" &&
                x.GetProperty("dependsOn").EnumerateArray().Any(y => y.GetString() == "pkg:nuget/Leaf@1.1.0"));
        Assert.False(Directory.Exists(Path.Combine(_root.FullName, "obj")));
        Assert.DoesNotContain(_root.FullName, first.Output);
    }

    [Fact]
    public async Task PackagedProcessIncludesItsOwnDllAndSelectsFrameworkDependenciesFromTrustedConfig()
    {
        Package("Older", "1.0.0");
        Package("Current", "1.0.0");
        Package("Parent", "1.0.0", """
            <group targetFramework="net6.0"><dependency id="Older" version="[1.0.0]"/></group>
            <group targetFramework="net10.0"><dependency id="Current" version="[1.0.0]"/></group>
            """);
        Package("Extra", "1.0.0");
        string input = Package("Dispatcher", "1.0.0", """
            <group targetFramework="net6.0"><dependency id="Older" version="[1.0.0]"/></group>
            <group targetFramework="net10.0">
              <dependency id="Parent" version="[1.0.0]"/>
              <dependency id="Extra" version="[1.0.0]"/>
            </group>
            """, Project(new() { ["Parent"] = "[2.0.0]", ["Stale"] = "[1.0.0]" }, tfm: "net10.0"));
        string config = Path.Combine(_root.FullName, "trusted.config");
        new XElement("configuration", new XElement("packageSources", new XElement("clear"),
            new XElement("add", new XAttribute("key", "Test"), new XAttribute("value", Feed))),
            new XElement("packageSourceCredentials", new XElement("Test",
                new XElement("add", new XAttribute("key", "Username"), new XAttribute("value", "Test")),
                new XElement("add", new XAttribute("key", "ClearTextPassword"), new XAttribute("value", "private-credential")))))
            .Save(config);
        var cache = Path.Combine(_root.FullName, "Cache");
        var result = await Run("sbom", input, "--configfile", config, "--cache", cache, "--format", "spdx-2.3");
        Assert.True(result.Code == 0, result.Error);
        Assert.DoesNotContain("private-credential", result.Output + result.Error);
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Assert.Equal(["Dispatcher", "Current", "Extra", "Parent"], root.GetProperty("packages").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(4, root.GetProperty("files").GetArrayLength());
        Assert.True(File.Exists(Path.Combine(cache, "current", "1.0.0", "current.1.0.0.nupkg")));
    }

    [Fact]
    public async Task ConfiguredFallbackPackagesRemainAvailableForAnIsolatedReplay()
    {
        Package("Orders", "1.0.0");
        File.WriteAllText(Input, Project(new() { ["Orders"] = "[1.0.0]" }));
        var fallback = Path.Combine(_root.FullName, "Fallback");
        var initial = await Run("sbom", Input, "--timestamp", Time, "--offline", Feed, "--cache", fallback);
        Assert.True(initial.Code == 0, initial.Error);
        var config = Path.Combine(_root.FullName, "fallback.config");
        new XElement("configuration", new XElement("packageSources", new XElement("clear")),
            new XElement("fallbackPackageFolders", new XElement("add", new XAttribute("key", "Test"),
                new XAttribute("value", fallback)))).Save(config);
        var cache = Path.Combine(_root.FullName, "Replay");
        var second = await Run("sbom", Input, "--timestamp", Time, "--configfile", config, "--cache", cache);
        Assert.True(second.Code == 0, second.Error);
        Assert.Equal(initial.Output, second.Output);
        var replay = await Run("sbom", Input, "--timestamp", Time, "--offline", cache);
        Assert.True(replay.Code == 0, replay.Error);
        Assert.Equal(initial.Output, replay.Output);
    }

    [Fact]
    public async Task ARealPackageNamedInventoryDoesNotCollideWithTheRestoreProject()
    {
        Package("Inventory", "1.0.0");
        File.WriteAllText(Input, Project(new() { ["Inventory"] = "[1.0.0]" }));
        var result = await Run("sbom", Input, "--offline", Feed);
        Assert.True(result.Code == 0, result.Error);
        Assert.Contains("pkg:nuget/Inventory@1.0.0", result.Output);
    }

    // The parent of the workspace is the temporary folder, which other users can share. The project needs
    // no package, so the restore uses no feed and fails only if the SDK reads one of these files.
    [Theory]
    [InlineData("nuget.config", "not xml")]
    [InlineData("global.json", """{"sdk":{"version":"1.2.3","rollForward":"disable"}}""")]
    [InlineData("global.json", """{"sdk":{"workloadVersion":"1.2.3"}}""")]
    [InlineData("Directory.Build.rsp", "-unknownSwitch")]
    public async Task FilesAboveTheWorkspaceDoNotChangeTheRestore(string name, string content)
    {
        File.WriteAllText(Path.Combine(_root.FullName, name), content);
        var restore = new NuGetRestore(_root.CreateSubdirectory("workspace").FullName,
            SbomCommand.Parse(["sbom", Input]), SpdxSha1.Hash);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var inventory = await restore.ResolveAsync(Automation.Parse(Project([]), "linux-x64"), timeout.Token);
        Assert.Empty(inventory.Packages);
    }

    [Fact]
    public async Task MissingStrictVersionNeverRollsForwardOrReplacesExistingFiles()
    {
        Package("Only", "2.0.0");
        File.WriteAllText(Input, Project(new() { ["Only"] = "[1.0.0]" }));
        var result = await Run("sbom", Input, "--offline", Feed);
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Output);
        Assert.DoesNotContain(Feed, result.Error);
        string text = Project(new() { ["Only"] = "[2.0.0]" });
        File.WriteAllText(Input, text);
        result = await Run("sbom", Input, "--offline", Feed, "--output", Input);
        Assert.Equal(2, result.Code);
        Assert.Equal(text, File.ReadAllText(Input));
    }

    [Fact]
    public async Task OfflineRejectsAReusedCacheAndAnAbsentFeed()
    {
        File.WriteAllText(Input, Project([]));
        var result = await Run("sbom", Input, "--offline", Feed, "--cache", _root.FullName);
        Assert.Equal(2, result.Code);
        result = await Run("sbom", Input, "--offline", Path.Combine(_root.FullName, "missing"));
        Assert.Equal(2, result.Code);
    }

    [Fact]
    public async Task SignaturePresenceDoesNotImplyVerification()
    {
        string input = Package("Dispatcher", "1.0.0", project: Project([]));
        using (var zip = ZipFile.Open(input, ZipArchiveMode.Update))
            Add(zip, ".signature.p7s", "invalid signature");
        var result = await Run("sbom", input, "--offline", Feed, "--verify-signatures");
        Assert.Equal(1, result.Code);
        Assert.Contains("verification-failed", result.Output);
        Assert.DoesNotContain(Feed, result.Error);
    }

    [Fact]
    public async Task ARefusedSha1StopsSpdxWithoutAnotherHashAndLeavesCycloneDxWorking()
    {
        Package("Only", "1.0.0");
        File.WriteAllText(Input, Project(new() { ["Only"] = "[1.0.0]" }));
        string file = Path.Combine(_root.FullName, "report.json");
        int calls = 0;
        string Refuse(Stream content)
        {
            calls++;
            throw new CryptographicException("private platform detail");
        }

        var spdx = await Run(Refuse, "sbom", Input, "--offline", Feed, "--format", "spdx-2.3", "--output", file);
        Assert.Equal(2, spdx.Code);
        Assert.Equal(1, calls);
        Assert.Contains("SPDX 2.3 requires SHA-1", spdx.Error);
        Assert.Contains("--format cyclonedx-1.6", spdx.Error);
        Assert.DoesNotContain("private", spdx.Error);
        Assert.Empty(spdx.Output);
        Assert.False(File.Exists(file));

        var cycloneDx = await Run(Refuse, "sbom", Input, "--offline", Feed);
        Assert.True(cycloneDx.Code == 0, cycloneDx.Error);
        Assert.Equal(1, calls);
    }

    private static string Project(Dictionary<string, string> dependencies, string platform = "Portable", string? tfm = null)
    {
        var manifest = new Dictionary<string, object> { ["name"] = "Order Process", ["targetFramework"] = platform,
            ["dependencies"] = dependencies, ["projectVersion"] = "1.0.0" };
        if (tfm != null) manifest.Add("dotNetVersion", tfm);
        return JsonSerializer.Serialize(manifest);
    }

    private string Package(string name, string version, string dependencies = "", string? project = null)
    {
        string file = Path.Combine(Feed, $"{name}.{version}.nupkg");
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        Add(archive, $"{name}.nuspec", $"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{name}</id><version>{version}</version><authors>Test</authors>
                <license type="expression">MIT</license><description>Test</description>
                <dependencies>{dependencies}</dependencies>
              </metadata>
            </package>
            """);
        Add(archive, "tools/sample.dll", "test payload");
        if (project != null) Add(archive, "content/project.json", project);
        return file;
    }

    private static void Add(ZipArchive zip, string name, string value)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(value);
    }

    private static Task<(int Code, string Output, string Error)> Run(params string[] args) => Run(sha1: null, args);

    private static async Task<(int Code, string Output, string Error)> Run(Func<Stream, string>? sha1, params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        int code = await SbomCommand.RunAsync(args, output, errors, timeout.Token, sha1);
        return (code, output.ToString(), errors.ToString());
    }

    public void Dispose() => _root.Delete(recursive: true);
}
