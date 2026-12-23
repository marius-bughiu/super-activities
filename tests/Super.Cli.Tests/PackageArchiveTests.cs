using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Super.Cli.Sbom;
using Xunit;

namespace Super.Cli.Tests;

public sealed class PackageArchiveTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super archive ");
    private string FileName => Path.Combine(_root.FullName, "private-package.nupkg");
    private const string Project = """{"name":"Process","targetFramework":"Portable","dependencies":{}}""";

    [Fact]
    public void SpdxVerificationUsesEveryRegularFileExceptNamedSpdxDocuments()
    {
        using (var zip = ZipFile.Open(FileName, ZipArchiveMode.Create))
        {
            Add(zip, "root.nuspec", Manifest());
            Add(zip, ".signature.p7s", "signature");
            zip.CreateEntry("lib/");
            Add(zip, "lib/a.dll", "abc");
            Add(zip, "lib/b.dll", "abc");
            Add(zip, "README", "important");
            Add(zip, "empty", "");
            Add(zip, "z.spdx", "one");
            Add(zip, @"docs\existing.SPDX.JSON", "two");
        }
        Assert.Null(PackageArchive.Read(FileName, []).Verification);
        var code = Assert.IsType<VerificationCode>(PackageArchive.Read(FileName, [], SpdxSha1.Hash).Verification);
        Assert.Equal(["./docs/existing.SPDX.JSON", "./z.spdx"], code.ExcludedFiles);
        string[] contents = [Manifest(), "signature", "abc", "abc", "important", ""];
        Assert.Equal(Sha1(string.Concat(contents.Select(Sha1).Order(StringComparer.Ordinal))), code.Value);
        static string Sha1(string content) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public void ReadsAllDllsWithContentHashesAndManagedIdentityFromTheImage()
    {
        var source = typeof(PackageArchiveTests).Assembly;
        var managed = File.ReadAllBytes(source.Location);
        using (var zip = ZipFile.Open(FileName, ZipArchiveMode.Create))
        {
            Add(zip, "root.nuspec", Manifest("""<license type="expression"> MIT OR Apache-2.0 </license>"""));
            Add(zip, ".signature.p7s", "placeholder");
            Add(zip, "tools/net10.0/renamed.DLL", managed);
            Add(zip, "runtimes/linux-x64/native/tool.dll", "abc");
            Add(zip, @"lib\net6.0\renamed.DLL", managed);
            Add(zip, "content/readme.txt", "Text");
            Add(zip, "content/auxiliary.nuspec", "This is not the package manifest.");
            Add(zip, "analyzers/tool.dll", "abc");
        }

        var dependencies = new[] { "pkg:nuget/Z@1.2.3", "pkg:nuget/A@4.5.6" };
        var package = PackageArchive.Read(FileName, dependencies, SpdxSha1.Hash);
        Assert.Equal("Example", package.Name);
        Assert.Equal("1.2.3-beta.1", package.Version);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FileName))), package.Sha256);
        Assert.Equal("signed-unverified", package.Signature);
        Assert.Equal("MIT OR Apache-2.0", package.LicenseExpression);
        Assert.Null(package.LicenseFile);
        Assert.Equal(dependencies.Reverse(), package.Dependencies);
        Assert.Equal(["analyzers/tool.dll", "lib/net6.0/renamed.DLL", "runtimes/linux-x64/native/tool.dll",
                      "tools/net10.0/renamed.DLL"], package.Files.Select(f => f.Path));
        Assert.Collection(package.Files, Native, Managed, Native, Managed);
        Assert.Equal(package.Files.Select(f => f with { Sha1 = null }), PackageArchive.Read(FileName, []).Files);
        Assert.Single(_root.EnumerateFileSystemInfos());

        void Managed(AssemblyFile file)
        {
            Assert.Equal(source.GetName().Name, file.Name);
            Assert.Equal(source.GetName().Version!.ToString(), file.Version);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(managed)), file.Sha256);
            Assert.Equal(Convert.ToHexStringLower(SHA1.HashData(managed)), file.Sha1);
        }

        static void Native(AssemblyFile file)
        {
            Assert.Equal("tool.dll", file.Name);
            Assert.Null(file.Version);
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", file.Sha256);
            Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", file.Sha1);
        }
    }

    [Theory]
    [InlineData("<license type='file'> licenses/NOTICE.txt </license>", "licenses/NOTICE.txt")]
    [InlineData("<licenseUrl>https://example.invalid/private</licenseUrl>", null)]
    [InlineData("<license type='url'>https://example.invalid/private</license>", null)]
    [InlineData("", null)]
    public void OnlyTheRootSignatureAndNugetLicenseMetadataCount(string license, string? expected)
    {
        using (var zip = ZipFile.Open(FileName, ZipArchiveMode.Create))
        {
            Add(zip, "Example.nuspec", $"<package><metadata><id>Example</id><version>1.0</version>{license}</metadata></package>");
            Add(zip, "content/.signature.p7s", "placeholder");
        }
        var package = PackageArchive.Read(FileName, []);
        Assert.Equal("unsigned", package.Signature);
        Assert.Equal(expected, package.LicenseFile);
        Assert.Null(package.LicenseExpression);
        Assert.Empty(package.Files);
    }

    [Theory]
    [InlineData("content/project.json", "net8.0-windows7.0", "net8.0", "net8.0-windows7.0")]
    [InlineData("content/project.json", "net8.0", null, "net8.0")]
    [InlineData(@"content\project.json", null, "net10.0", "net10.0")]
    [InlineData("project.json", null, null, "net8.0")]
    public void InfersTheTargetEvenWhenThePackedManifestOmitsDotNetVersion(
        string path, string? group, string? tfm, string expected)
    {
        using (var zip = ZipFile.Open(FileName, ZipArchiveMode.Create))
        {
            Add(zip, "Example.nuspec", Manifest(group == null ? "" : Group(group)));
            Add(zip, path, "\uFEFF" + (expected.Contains("-windows") ? Project.Replace("Portable", "Windows") : Project));
            if (tfm != null)
            {
                Add(zip, $"lib/{tfm}/Process.dll", "one");
                Add(zip, $"lib/{tfm}/Process_Expressions.dll", "two");
            }
            Add(zip, "tools/net6.0/other.dll", "tool");
        }
        var project = PackageArchive.ReadProject(FileName);
        Assert.Equal("Process", project.Name);
        Assert.Equal(expected, project.Framework);
    }

    [Theory]
    [InlineData("../bad.dll")]
    [InlineData("lib/./bad.dll")]
    [InlineData("/bad.dll")]
    [InlineData(@"c:\bad.dll")]
    public void RejectsNonRelativeFileNames(string name)
    {
        using (var zip = ZipFile.Open(FileName, ZipArchiveMode.Create))
        {
            Add(zip, "Example.nuspec", Manifest(""));
            Add(zip, name, "bytes");
        }
        AssertSafeFailure(() => PackageArchive.Read(FileName, []));
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("duplicate")]
    [InlineData("conflicting")]
    public void RejectsMissingOrAmbiguousProjectMetadata(string problem)
    {
        using (var zip = ZipFile.Open(FileName, ZipArchiveMode.Create))
        {
            Add(zip, "Example.nuspec", Manifest(Group("net8.0")));
            if (problem != "absent") Add(zip, "content/project.json", Project);
            if (problem == "duplicate") Add(zip, "content/Project.json", Project);
            if (problem == "conflicting") Add(zip, "lib/net6.0/Process.dll", "binary");
        }
        AssertSafeFailure(() => PackageArchive.ReadProject(FileName));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("invalid-zip")]
    [InlineData("no-manifest")]
    [InlineData("multiple-manifests")]
    [InlineData("malformed-xml")]
    [InlineData("doctype")]
    [InlineData("no-id")]
    [InlineData("duplicate-dll")]
    public void ArchiveFailuresDoNotDisclosePathsOrPayloads(string problem)
    {
        if (problem == "invalid-zip") File.WriteAllText(FileName, "private-content");
        else if (problem != "missing")
        {
            using var zip = ZipFile.Open(FileName, ZipArchiveMode.Create);
            if (problem != "no-manifest")
                Add(zip, "Example.nuspec", problem switch
                {
                    "malformed-xml" => "<private-content>",
                    "doctype" => "<!DOCTYPE package>" + Manifest(),
                    "no-id" => Manifest().Replace("<id>Example</id>", ""),
                    _ => Manifest()
                });
            if (problem == "multiple-manifests") Add(zip, "Other.nuspec", Manifest());
            if (problem == "duplicate-dll")
            {
                Add(zip, "tools/file.dll", "one");
                Add(zip, @"tools\file.dll", "two");
            }
        }
        AssertSafeFailure(() => PackageArchive.Read(FileName, []));
    }

    private static void AssertSafeFailure(Action read)
    {
        var error = Assert.Throws<InvalidDataException>(read);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private", error.Message);
    }

    private static string Manifest(string extra = "") => $"""
        <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
          <metadata><id>Example</id><version>1.2.3-beta.1</version>{extra}</metadata>
        </package>
        """;

    private static string Group(string tfm) => $"<dependencies><group targetFramework='{tfm}' /></dependencies>";

    private static void Add(ZipArchive zip, string name, string text) => Add(zip, name, Encoding.UTF8.GetBytes(text));

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using var entry = zip.CreateEntry(name).Open();
        entry.Write(bytes);
    }

    public void Dispose() => _root.Delete(true);
}
