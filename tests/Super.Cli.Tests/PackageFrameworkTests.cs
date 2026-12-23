using System.IO.Compression;
using Super.Cli.Sbom;
using Xunit;

namespace Super.Cli.Tests;

public sealed class PackageFrameworkTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super frameworks ");

    [Theory]
    [InlineData("Legacy", ".NETFramework4.6.1", "net461", "net461")]
    [InlineData("Legacy", ".NETFramework4.6.1", null, "net461")]
    [InlineData("Legacy", ".NETFramework,Version=v4.6.1", "NET461", "net461")]
    [InlineData("Portable", ".NETCoreApp6.0", null, "net6.0")]
    [InlineData("Portable", ".NETCoreApp, Version=v6.0", "net6.0", "net6.0")]
    [InlineData("Windows", ".NETCoreApp8.0", "net8.0-windows7.0", "net8.0-windows7.0")]
    [InlineData("Windows", ".NETCoreApp8.0-windows7.0", "net8.0", "net8.0-windows7.0")]
    [InlineData("Windows", ".NETCoreApp,Version=v8.0", "net8.0-windows", "net8.0-windows7.0")]
    [InlineData("Portable", ".NETCOREAPP10.0", "net10.0", "net10.0")]
    [InlineData("Portable", ".NETCoreApp,Version=v10.0", null, "net10.0")]
    public void NormalizesLongGroupNamesBeforeComparingAndSelectingTheProjectTarget(
        string platform, string group, string? library, string expected)
    {
        var path = Package(platform, group, library);
        Assert.Equal(expected, PackageArchive.ReadProject(path).Framework);
        Assert.Equal(expected, Automation.Load(path, "win-x64").Framework);
    }

    [Theory]
    [InlineData("Legacy", ".NETFramework4.6.2", "net461")]
    [InlineData("Legacy", ".NETFramework,Version=v4.6.1,Profile=Client", null)]
    [InlineData("Portable", ".NETCoreApp6.0", "net8.0")]
    [InlineData("Portable", ".NETCoreApp9.0", null)]
    [InlineData("Portable", ".NETCoreApp8.0", "net8.0-windows7.0")]
    [InlineData("Windows", ".NETCoreApp8.0-windows7.0", "net8.0-windows10.0")]
    public void StillRejectsIncompatibleVersionsProfilesAndPlatforms(string platform, string group, string? library)
    {
        var path = Package(platform, group, library);
        Assert.Throws<InvalidDataException>(() => Automation.Load(path, "win-x64"));
    }

    private string Package(string platform, string group, string? library)
    {
        string path = Path.Combine(_root.FullName, "Process.nupkg");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var manifest = new StreamWriter(zip.CreateEntry("Process.nuspec").Open()))
            manifest.Write($"""
                <package><metadata><id>Process</id><version>1.0.0</version>
                  <dependencies><group targetFramework="{group}"/></dependencies>
                </metadata></package>
                """);
        using (var project = new StreamWriter(zip.CreateEntry("content/project.json").Open()))
            project.Write($$$"""{"name":"Process","targetFramework":"{{{platform}}}","dependencies":{}}""");
        if (library != null) zip.CreateEntry($"lib/{library}/Process.dll");
        return path;
    }

    public void Dispose() => _root.Delete(true);
}
