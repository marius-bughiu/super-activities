using System.IO.Compression;
using Super.Cli.Sbom;
using Xunit;

namespace Super.Cli.Tests;

public sealed class PackageDependencyTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super dependencies ");

    [Fact]
    public void FlatNuspecDependenciesReplaceEmbeddedVersionsAndRemoveStaleReferences()
    {
        var path = Package("""
            <dependencies>
              <dependency id="Shared" version="[2.1.0]" />
              <dependency id="Packaged.Only" version="[1.0.0, 3.0.0)" />
            </dependencies>
            """);
        var dependencies = Automation.Load(path, null).Packages;
        Assert.Equal(["Packaged.Only", "Shared"], dependencies.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("[2.1.0]", dependencies["shared"]);
        Assert.Equal("[1.0.0, 3.0.0)", dependencies["Packaged.Only"]);
    }

    [Fact]
    public void AbsentDependencySectionPreservesEmbeddedReferences()
    {
        var dependencies = Automation.Load(Package(""), null).Packages;
        Assert.Equal(["Shared", "Source.Only"], dependencies.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("[1.0.0]", dependencies["Shared"]);
        Assert.Equal("1.2.3", dependencies["Source.Only"]);
    }

    [Theory]
    [InlineData("<dependencies/>")]
    [InlineData("<dependencies><group/></dependencies>")]
    [InlineData("<dependencies><group targetFramework='net8.0'/></dependencies>")]
    [InlineData("<dependencies><group><dependency id='Other' version='1'/></group><group targetFramework='net8.0'/></dependencies>")]
    public void ExplicitlyEmptyDependenciesDoNotFallBackToOtherReferences(string section)
    {
        Assert.Empty(Automation.Load(Package(section), null).Packages);
    }

    [Theory]
    [InlineData("Legacy", "net461", ".NETFramework4.6.1", "net461")]
    [InlineData("Windows", "net8.0", "net8.0-windows7.0", "net8.0-windows7.0")]
    [InlineData("Portable", "net8.0", ".NETCoreApp8.0", "net8.0")]
    public void SelectsTheMatchingDependencyGroupInsteadOfTheFallback(
        string platform, string library, string group, string expected)
    {
        var path = Package($"""
            <dependencies>
              <group><dependency id="Fallback" version="9.0.0"/></group>
              <group targetFramework="{group}"><dependency id="Target" version="[2.0.0]"/></group>
            </dependencies>
            """, platform, library);
        var automation = Automation.Load(path, null);
        Assert.Equal(expected, automation.Framework);
        Assert.Equal(new KeyValuePair<string, string>("Target", "[2.0.0]"), Assert.Single(automation.Packages));
    }

    [Fact]
    public void UnqualifiedGroupAppliesWhenItIsTheOnlyGroup()
    {
        var path = Package("""
            <dependencies><group><dependency id="Fallback" version="1.5.0"/></group></dependencies>
            """);
        Assert.Equal(new KeyValuePair<string, string>("Fallback", "1.5.0"), Assert.Single(Automation.Load(path, null).Packages));
    }

    [Fact]
    public void DistinctFrameworkGroupsAreAlternativesForThePackagedLibrary()
    {
        var path = Package("""
            <dependencies>
              <group targetFramework="net6.0"><dependency id="Shared" version="[6.0.0]"/></group>
              <group targetFramework="net8.0"><dependency id="Shared" version="[8.0.0]"/></group>
            </dependencies>
            """);
        var automation = Automation.Load(path, null);
        Assert.Equal("net8.0", automation.Framework);
        Assert.Equal(new KeyValuePair<string, string>("Shared", "[8.0.0]"), Assert.Single(automation.Packages));
    }

    [Theory]
    [InlineData("net6.0-windows", "net6.0-windows7.0", "net6.0-windows7.0", false)]
    [InlineData("net8.0-windows", "net8.0-windows7.0", "net8.0-windows7.0", true)]
    [InlineData("net8.0-windows7.0", "net8.0-windows", "net8.0-windows7.0", true)]
    [InlineData("net10.0-windows7.0.0.0", ".NETCoreApp10.0-windows", "net10.0-windows7.0", false)]
    [InlineData("net8.0-windows7", "net8.0-windows7.0.0", "net8.0-windows7.0", true)]
    [InlineData("net8.0-windows10.0.19041", "net8.0-windows10.0.19041.0", "net8.0-windows10.0.19041.0", true)]
    public void EquivalentWindowsVersionsSelectThePlatformSpecificReferences(
        string library, string group, string expected, bool includeNeutral)
    {
        string neutral = includeNeutral
            ? $"<group targetFramework='{library.Split('-')[0]}'><dependency id='Neutral' version='1'/></group>"
            : "";
        var path = Package($"""
            <dependencies>
              {neutral}
              <group targetFramework="{group}"><dependency id="WindowsOnly" version="[2.0.0]"/></group>
            </dependencies>
            """, "Windows", library);
        var project = Automation.Load(path, null);
        Assert.Equal(expected, project.Framework);
        Assert.Equal("WindowsOnly", Assert.Single(project.Packages).Key);
    }

    [Theory]
    [InlineData("net8.0-windows7.0", "Older")]
    [InlineData("net8.0-windows10.0", "Newer")]
    public void QualifiedProcessLibrarySelectsItsExactGroupBeforeOtherWindowsTargets(string library, string package)
    {
        var path = Package("""
            <dependencies>
              <group targetFramework="net8.0-windows10.0"><dependency id="Newer" version="2"/></group>
              <group targetFramework="net8.0"><dependency id="Neutral" version="3"/></group>
              <group targetFramework="net8.0-windows7.0"><dependency id="Older" version="1"/></group>
              <group><dependency id="Default" version="4"/></group>
            </dependencies>
            """, "Windows", library);
        var project = Automation.Load(path, null);
        Assert.Equal(library, project.Framework);
        Assert.Equal(package, Assert.Single(project.Packages).Key);
    }

    [Fact]
    public void UnqualifiedLibraryDoesNotChooseArbitrarilyBetweenTwoWindowsVersions()
    {
        var path = Package("""
            <dependencies>
              <group targetFramework="net8.0-windows7.0"/>
              <group targetFramework="net8.0-windows10.0"/>
            </dependencies>
            """, "Windows");
        Assert.Throws<InvalidDataException>(() => Automation.Load(path, null));
    }

    [Fact]
    public void QualifiedLibraryKeepsItsPlatformWhenOnlyANeutralOrNewerTargetIsAvailable()
    {
        var path = Package("""
            <dependencies>
              <group targetFramework="net8.0"><dependency id="Neutral" version="3"/></group>
              <group targetFramework="net8.0-windows10.0"><dependency id="Newer" version="2"/></group>
            </dependencies>
            """, "Windows", "net8.0-windows7.0");
        var project = Automation.Load(path, null);
        Assert.Equal("net8.0-windows7.0", project.Framework);
        Assert.Equal("Neutral", Assert.Single(project.Packages).Key);
    }

    [Theory]
    [InlineData("<group targetFramework='net8.0'/><group targetFramework='.NETCoreApp8.0'/>")]
    [InlineData("<group targetFramework='net8.0-windows'/><group targetFramework='net8.0-windows7.0'/><group/>")]
    [InlineData("<group/><group/>")]
    [InlineData("<dependency id='Flat' version='1'/><group targetFramework='net8.0'/>")]
    [InlineData("<dependency version='1'/>")]
    [InlineData("<dependency id='Missing.Version'/>")]
    [InlineData("<dependency id='Bad Id' version='1'/>")]
    [InlineData("<dependency id='Bad.Version' version='invalid'/>")]
    [InlineData("<dependency id='A' version='1'/><dependency id='a' version='2'/>")]
    [InlineData("<group targetFramework='net8.0'><dependency id='X' version='1'/><dependency id='X' version='1'/></group>")]
    public void AmbiguousOrMalformedDeclarationsNeverUseTheEmbeddedFallback(string declarations)
    {
        var path = Package($"<dependencies>{declarations}</dependencies>");
        Assert.Throws<InvalidDataException>(() => Automation.Load(path, null));
    }

    private string Package(string section, string platform = "Portable", string library = "net8.0")
    {
        string path = Path.Combine(_root.FullName, "Process.nupkg");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var manifest = new StreamWriter(zip.CreateEntry("Process.nuspec").Open()))
            manifest.Write($"""
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata><id>Process</id><version>1.0.0</version>{section}</metadata>
                </package>
                """);
        using (var project = new StreamWriter(zip.CreateEntry("content/project.json").Open()))
            project.Write($$"""
                {"name":"Process","targetFramework":"{{platform}}","dotNetVersion":"{{library.Split('-')[0]}}",
                 "dependencies":{"Shared":"[1.0.0]","Source.Only":"1.2.3"}
                }
                """);
        zip.CreateEntry($"lib/{library}/Process.dll");
        return path;
    }

    public void Dispose() => _root.Delete(true);
}
