using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace ReleaseTools.Tests;

public sealed class SbomTests : IDisposable
{
    private const string Id = "M.Super.Sample.Activities";
    private const string Dll = "lib/net6.0/Super.Sample.Activities.dll";
    private const string Native = "runtimes/win-x64/native/Helper.dll";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private string Package => Path.Combine(_directory.FullName, $"{Id}.2.2.0.nupkg");
    private string Assets => Path.Combine(_directory.FullName, "project.assets.json");
    private string Output => Path.Combine(_directory.FullName, $"{Id}.2.2.0.cdx.json");

    [Fact]
    public void InventoryIdentifiesTheBuiltArchiveAndEachDllReproducibly()
    {
        Create([Dll, Native]);
        var bom = Generate();
        Assert.Equal("CycloneDX", bom.GetProperty("bomFormat").GetString());
        Assert.Equal("1.6", bom.GetProperty("specVersion").GetString());
        var serial = bom.GetProperty("serialNumber").GetString()!;
        Assert.StartsWith("urn:uuid:", serial);
        Assert.True(Guid.TryParseExact(serial["urn:uuid:".Length..], "D", out _));
        var root = bom.GetProperty("metadata").GetProperty("component");
        Assert.Equal(Id, root.GetProperty("name").GetString());
        Assert.Equal("library", root.GetProperty("type").GetString());
        Assert.Equal("2.2.0", root.GetProperty("version").GetString());
        CheckHash(root, File.ReadAllBytes(Package));

        var files = bom.GetProperty("components").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "file")
            .ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.Equal(2, files.Count);
        foreach (var path in new[] { Dll, Native })
            CheckHash(files[path], Encoding.UTF8.GetBytes(path));

        var second = Path.Combine(_directory.FullName, "repeat.cdx.json");
        Sbom.Generate(Package, Assets, second);
        Assert.Equal(File.ReadAllBytes(Output), File.ReadAllBytes(second));
    }

    [Fact]
    public void ToolInventoryHashesEachBundledDllWithoutInventingLibraryPins()
    {
        string[] dlls = ["tools/net10.0/any/Super.Cli.dll", "tools/net10.0/any/Super.Extensions.Core.dll",
            "tools/net10.0/any/Super.Extensions.Abstractions.dll"];
        using (var archive = ZipFile.Open(Package, ZipArchiveMode.Create))
        {
            foreach (var dll in dlls)
                using (var stream = archive.CreateEntry(dll).Open()) stream.Write(Encoding.UTF8.GetBytes(dll));
            using var spec = new StreamWriter(archive.CreateEntry("M.Super.Cli.nuspec").Open());
            spec.Write("""
                <package xmlns="urn:test"><metadata><id>M.Super.Cli</id><version>1.0.0</version>
                <packageTypes><packageType name="DotnetTool" /></packageTypes>
                </metadata></package>
                """);
        }
        File.WriteAllText(Assets, """
            {"project":{"restore":{"projectName":"M.Super.Cli"},"frameworks":{"net10.0":{"dependencies":{
                "Library":{"target":"Package","version":"[2.0.0, )"},
                "MinVer":{"target":"Package","version":"[5.0.0, )","suppressParent":"All"}}}}},
             "targets":{"net10.0":{
                "MinVer/5.0.0":{"type":"package"},
                "Library/2.0.0":{"type":"package","dependencies":{"Inner":"1.0.0"}},
                "Inner/1.0.0":{"type":"package"},
                "M.Super.Extensions.Core/1.0.0":{"type":"project","dependencies":{"M.Super.Extensions.Abstractions":"1.0.0"}},
                "M.Super.Extensions.Abstractions/1.0.0":{"type":"project"}}}}
            """);

        var bom = Generate();
        var root = bom.GetProperty("metadata").GetProperty("component");
        Assert.Equal("application", root.GetProperty("type").GetString());
        Assert.Equal("M.Super.Cli", root.GetProperty("name").GetString());
        var files = bom.GetProperty("components").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.Equal(["Inner", "Library"], files.Keys.Except(dlls).Order());
        var direct = Assert.Single(bom.GetProperty("dependencies").EnumerateArray(),
            item => item.GetProperty("ref").GetString() == root.GetProperty("bom-ref").GetString());
        var children = direct.GetProperty("dependsOn").EnumerateArray().Select(c => c.GetString()).ToArray();
        Assert.Contains("pkg:nuget/Library@2.0.0", children);
        foreach (var dll in dlls)
        {
            Assert.Equal("file", files[dll].GetProperty("type").GetString());
            CheckHash(files[dll], Encoding.UTF8.GetBytes(dll));
            Assert.Contains(files[dll].GetProperty("bom-ref").GetString(), children);
        }
    }

    [Fact]
    public void FollowsOnlyPackedDependenciesWithTheActualSiblingPinAndResolvedTransitives()
    {
        Create([Dll]);
        var bom = Generate();
        var libraries = bom.GetProperty("components").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "library")
            .ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.Equal(3, libraries.Count);
        foreach (var (name, version) in new[] { ("M.Super.Extensions", "2.1.3"), ("Client", "4.0.0"), ("Shared", "3.1.0") })
        {
            Assert.Equal(version, libraries[name].GetProperty("version").GetString());
            Assert.Equal($"pkg:nuget/{name}@{version}", libraries[name].GetProperty("purl").GetString(), ignoreCase: true);
        }

        var edges = bom.GetProperty("dependencies").EnumerateArray().ToDictionary(item => item.GetProperty("ref").GetString()!);
        string[] Children(JsonElement item) => edges[item.GetProperty("bom-ref").GetString()!]
            .GetProperty("dependsOn").EnumerateArray().Select(child => child.GetString()!).ToArray();
        var direct = Children(bom.GetProperty("metadata").GetProperty("component"));
        var shared = libraries["Shared"].GetProperty("bom-ref").GetString()!;
        Assert.DoesNotContain(shared, direct);
        foreach (var name in new[] { "M.Super.Extensions", "Client" })
        {
            Assert.Contains(libraries[name].GetProperty("bom-ref").GetString()!, direct);
            Assert.Equal(shared, Assert.Single(Children(libraries[name])));
        }
    }

    [Fact]
    public void EmptyDependencyGroupIncludesOnlyThePackagedDll()
    {
        Create([Dll], standalone: true);
        var file = Assert.Single(Generate().GetProperty("components").EnumerateArray());
        Assert.Equal(Dll, file.GetProperty("name").GetString());
        Assert.Equal("file", file.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("1.2.3", false)]
    [InlineData("1.3.0-rc.2", true)]
    public void ReadsTransitiveProjectVersionFromThePackedParent(string pin, bool separateDirectory)
    {
        Create([Dll]);
        AddTransitiveProject();
        var folder = separateDirectory ? _directory.CreateSubdirectory("siblings").FullName : _directory.FullName;
        CreateParent(folder, "M.Super.Extensions", "2.1.3", pin);
        Sbom.Generate(Package, Assets, Output, separateDirectory ? folder : null);
        var bom = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Output));
        var child = Assert.Single(bom.GetProperty("components").EnumerateArray(),
            item => item.GetProperty("name").GetString() == "M.Super.Extensions.Abstractions");
        Assert.Equal(pin, child.GetProperty("version").GetString());
        var edges = bom.GetProperty("dependencies").EnumerateArray().ToDictionary(item => item.GetProperty("ref").GetString()!);
        IEnumerable<string?> Children(string id) =>
            edges[id].GetProperty("dependsOn").EnumerateArray().Select(c => c.GetString());
        var reference = child.GetProperty("bom-ref").GetString();
        Assert.Contains(reference, Children("pkg:nuget/M.Super.Extensions@2.1.3"));
        Assert.DoesNotContain(reference, Children($"pkg:nuget/{Id}@2.2.0"));
    }

    [Theory]
    [InlineData("M.Super.Other", "2.1.3", "1.2.3")]
    [InlineData("M.Super.Extensions", "2.1.4", "1.2.3")]
    [InlineData("M.Super.Extensions", "2.1.3", null)]
    [InlineData("M.Super.Extensions", "2.1.3", "[1.2.3, )")]
    public void RejectsWrongParentAndMissingOrInvalidPins(string id, string version, string? pin)
    {
        Create([Dll]);
        AddTransitiveProject();
        Assert.Throws<FileNotFoundException>(() => Generate());
        CreateParent(_directory.FullName, id, version, pin);
        Assert.Throws<InvalidDataException>(() => Generate());
    }

    private void AddTransitiveProject()
    {
        var assets = JsonNode.Parse(File.ReadAllText(Assets))!;
        var target = assets["targets"]!["net6.0"]!;
        target["M.Super.Extensions.Abstractions/1.0.0"] = new JsonObject { ["type"] = "project" };
        target["M.Super.Extensions/1.0.0"]!["dependencies"]!["M.Super.Extensions.Abstractions"] = "1.0.0";
        File.WriteAllText(Assets, assets.ToJsonString());
    }

    private static void CreateParent(string folder, string id, string version, string? pin)
    {
        using var zip = ZipFile.Open(Path.Combine(folder, "M.Super.Extensions.2.1.3.nupkg"), ZipArchiveMode.Create);
        using var spec = new StreamWriter(zip.CreateEntry("M.Super.Extensions.nuspec").Open());
        var dep = pin == null ? "" : $"""<dependency id="M.Super.Extensions.Abstractions" version="{pin}"/>""";
        spec.Write($"""
            <package xmlns="urn:test"><metadata><id>{id}</id><version>{version}</version>
            <dependencies><group targetFramework="net6.0">{dep}</group></dependencies>
            </metadata></package>
            """);
    }

    [Theory]
    [InlineData(Id, "M.Super.Other.Activities")]
    [InlineData("Shared/3.1.0", "Missing/3.1.0")]
    public void RejectsWrongProjectOrMissingTransitiveNode(string original, string replacement)
    {
        Create([Dll]);
        File.WriteAllText(Assets, File.ReadAllText(Assets).Replace(original, replacement));
        Assert.Throws<InvalidDataException>(() => Generate());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("lib/../../Outside.dll")]
    public void RequiresSafeDllEntries(string? path)
    {
        Create(path == null ? [] : [path]);
        Assert.Throws<InvalidDataException>(() => Generate());
    }

    private static void CheckHash(JsonElement component, byte[] bytes)
    {
        var hash = Assert.Single(component.GetProperty("hashes").EnumerateArray(),
            item => item.GetProperty("alg").GetString() == "SHA-256");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), hash.GetProperty("content").GetString(), ignoreCase: true);
    }

    private JsonElement Generate()
    {
        Sbom.Generate(Package, Assets, Output);
        return JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Output));
    }

    private void Create(string[] dlls, bool standalone = false)
    {
        using var zip = ZipFile.Open(Package, ZipArchiveMode.Create);
        foreach (var name in dlls.Append("README.md"))
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(name));
        }
        var dependencies = standalone ? "" : """
            <dependency id="M.Super.Extensions" version="2.1.3" exclude="Build,Analyzers" />
            <dependency id="Client" version="4.0.0" exclude="Build,Analyzers" />
            """;
        using (var spec = new StreamWriter(zip.CreateEntry(Id + ".nuspec").Open()))
            spec.Write($"""
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{Id}</id><version>2.2.0</version>
                    <dependencies><group targetFramework="net6.0">{dependencies}</group></dependencies>
                  </metadata>
                </package>
                """);
        // Restore sees a project placeholder. The release version comes from the packed dependency.
        File.WriteAllText(Assets, """
            {
              "version": 3,
              "targets": { "net6.0": {
                "M.Super.Extensions/1.0.0": { "type": "project", "dependencies": { "Shared": "3.1.0" } },
                "Client/4.0.0": { "type": "package", "dependencies": { "Shared": "3.0.0" }, "runtime": { "lib/net6.0/Client.dll": {} } },
                "Shared/3.1.0": { "type": "package", "runtime": { "lib/net6.0/Shared.dll": {} } },
                "MinVer/5.0.0": { "type": "package", "build": { "build/MinVer.targets": {} } },
                "UiPath.Activities.Api/24.10.1": { "type": "package", "runtime": { "lib/net6.0/UiPath.Activities.Api.dll": {} } }
              } },
              "project": {
                "restore": { "projectName": "M.Super.Sample.Activities" },
                "frameworks": { "net6.0": { "dependencies": {
                  "Client": { "target": "Package", "version": "[4.0.0, )" },
                  "MinVer": { "target": "Package", "suppressParent": "All" },
                  "UiPath.Activities.Api": { "target": "Package", "suppressParent": "All" }
                } } }
              }
            }
            """);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
