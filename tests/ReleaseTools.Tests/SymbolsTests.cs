using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace ReleaseTools.Tests;

public sealed class SymbolsTests : IDisposable
{
    private const string Commit = "aabbccddeeff0011223344556677889900aabbcc";
    private const string Url = "https://raw.githubusercontent.com/marius-bughiu/super-activities/" + Commit + "/*";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData("/_/")]
    [InlineData("/Users/example/project/")]
    [InlineData(@"D:\a\super-activities\super-activities\")]
    public void AcceptsCiAndLocalSourceRoots(string root)
    {
        const string file = "src/Probe/Probe.cs";
        byte[] source = "// checked in\n"u8.ToArray();
        Symbols.Verify(Create(root: root, document: root + file, original: source), Commit, path =>
        {
            Assert.Equal(file, path);
            return source;
        });
    }

    [Fact]
    public void RejectsTrackedSourceThatDiffersFromTheCommit()
    {
        var package = Create(original: "// local edits"u8.ToArray());
        var error = Assert.Throws<InvalidDataException>(() =>
            Symbols.Verify(package, Commit, _ => "// committed"u8.ToArray()));
        Assert.Contains("checksum", error.Message);
    }

    [Theory]
    [InlineData("/_/src/Probe/obj/Release/Probe.AssemblyInfo.cs")]
    [InlineData("/_/src/Probe/Generated.g.cs")]
    [InlineData("/_/src/../other/Outside.cs")]
    [InlineData("/external/Bindings.cs")]
    public void GeneratedOrUnmappedFilesNeedEmbeddedSource(string document)
    {
        var package = Create(document: document);
        var error = Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit));
        Assert.Contains("embedded", error.Message);
        Symbols.Verify(Create(document: document, embedded: [0, 0, 0, 0, 47, 47], original: [47, 47]), Commit);
    }

    [Fact]
    public void AcceptsEmptyEmbeddedDocument() =>
        Symbols.Verify(Create(embedded: [0, 0, 0, 0], original: [], useSha1: true), Commit);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecodedSourceMustMatchDocumentChecksum(bool compressed)
    {
        byte[] source = "// original"u8.ToArray();
        byte[] embedded = compressed ? Compress(source) : [0, 0, 0, 0, .. source];
        Symbols.Verify(Create(embedded: embedded, original: source), Commit);
        var changed = Create(embedded: embedded, original: "// modified"u8.ToArray());
        var error = Assert.Throws<InvalidDataException>(() => Symbols.Verify(changed, Commit));
        Assert.Contains("checksum", error.Message);
    }

    [Fact]
    public void RejectsMissingDocumentChecksum()
    {
        var package = Create(embedded: [0, 0, 0, 0, 47, 47]);
        var error = Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit));
        Assert.Contains("checksum", error.Message);
    }

    private static byte[] Compress(byte[] source)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            writer.Write(source.Length);
        using (var compressor = new DeflateStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            compressor.Write(source);
        return buffer.ToArray();
    }

    [Fact]
    public void CompressedSourceMustDecodeToExactlyItsDeclaredSize()
    {
        var source = new byte[16385];
        var valid = Compress(source);
        Symbols.Verify(Create(embedded: valid, original: source), Commit);

        foreach (byte[] invalid in new byte[][]
        {
            [1, 0, 0, 0, 7], // reserved DEFLATE block type
            valid[..(valid.Length / 2)],
            valid[..^1],
            [.. BitConverter.GetBytes(source.Length - 1), .. valid[4..]],
            [.. BitConverter.GetBytes(source.Length + 1), .. valid[4..]],
            [.. BitConverter.GetBytes(int.MaxValue), .. valid[4..]],
            [255, 255, 255, 255, 0],
            [0, 0, 0]
        })
            Assert.Throws<InvalidDataException>(() => Symbols.Verify(Create(embedded: invalid, original: source), Commit));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://raw.githubusercontent.com/marius-bughiu/super-activities/main/*")]
    [InlineData("https://raw.githubusercontent.com/other/super-activities/" + Commit + "/*")]
    public void RequiresSourceLinkToThisRepositoryAndCommit(string? url)
    {
        var package = Create(url: url);
        var error = Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit));
        Assert.Contains("Source Link", error.Message);
    }

    [Fact]
    public void RejectsWrongCommitAndAbbreviatedCommit()
    {
        var package = Create();
        Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, new string('b', 40)));
        Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit[..7]));
    }

    [Theory]
    [InlineData("CodeView")]
    [InlineData("checksum")]
    [InlineData("version")]
    public void IdentityAndContentsMustBothMatch(string mismatch)
    {
        var package = Create(mismatch: mismatch);
        var error = Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit));
        Assert.Contains(mismatch, error.Message);
    }

    [Fact]
    public void RequiresTheCompanionAndTheMatchingFrameworkPath()
    {
        var package = Create(pdbPath: "lib/net8.0/Probe.pdb");
        var missing = Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit));
        Assert.Contains("lib/net6.0/Probe.pdb", missing.Message);
        File.Delete(Path.ChangeExtension(package, ".snupkg"));
        var absent = Assert.Throws<InvalidDataException>(() => Symbols.Verify(package, Commit));
        Assert.Contains("symbol package", absent.Message);
    }

    [Theory]
    [InlineData("Super.Cli")]
    [InlineData("Super.Extensions.Core")]
    [InlineData("Super.Extensions.Abstractions")]
    public void ToolVerifiesInstalledSymbolsAndCompanionAgainstTheCommittedSource(string assembly)
    {
        byte[] source = "// source"u8.ToArray();
        var path = Create(toolAssembly: "Super.Cli", original: source);
        foreach (var name in new[] { "Super.Extensions.Core", "Super.Extensions.Abstractions" })
            Create(toolAssembly: name, original: source, appendTo: path);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry("tools/net10.0/any/Library.dll");
        int verified = 0;
        Symbols.Verify(path, Commit, _ => { verified++; return source; });
        Assert.Equal(3, verified);
        Assert.Throws<InvalidDataException>(() => Symbols.Verify(path, Commit, _ => "// changed"u8.ToArray()));

        string pdb = $"tools/net10.0/any/{assembly}.pdb";
        void Verify() => Symbols.Verify(path, Commit, _ => source);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            zip.GetEntry(pdb)!.Delete();
        Assert.Contains("Missing " + pdb, Assert.Throws<InvalidDataException>(Verify).Message);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            zip.CreateEntry(pdb);
        Assert.Contains("differs", Assert.Throws<InvalidDataException>(Verify).Message);
    }

    // Generate a matched portable PDB and PE entirely in memory. Cases differ by one input.
    private string Create(string root = "/_/", string? url = Url, string document = "/_/src/Probe/Probe.cs",
        byte[]? embedded = null, string? mismatch = null, string? pdbPath = null,
        byte[]? original = null, bool useSha1 = false, string? toolAssembly = null, string? appendTo = null)
    {
        bool tool = toolAssembly != null;
        string assembly = toolAssembly ?? "Probe";
        string idName = tool ? "M.Super.Cli" : "Probe";
        string prefix = tool ? "tools/net10.0/any/" : "lib/net6.0/";
        pdbPath ??= prefix + assembly + ".pdb";
        var metadata = new MetadataBuilder();
        var module = metadata.AddModule(0, metadata.GetOrAddString(assembly + ".dll"), default, default, default);
        var symbols = new MetadataBuilder();
        var algorithm = useSha1 ? new Guid("FF1816EC-AA5E-4D10-87F7-6F4963833460")
            : new Guid("8829D00F-11B8-4213-878B-770E8597AC16");
        var source = symbols.AddDocument(symbols.GetOrAddDocumentName(document),
            original == null ? default : symbols.GetOrAddGuid(algorithm),
            original == null ? default : symbols.GetOrAddBlob(useSha1 ? SHA1.HashData(original) : SHA256.HashData(original)),
            default);
        if (embedded != null)
            symbols.AddCustomDebugInformation(source, symbols.GetOrAddGuid(new Guid("0E8A571B-6926-466E-B4AD-8AB04611F5FE")),
                symbols.GetOrAddBlob(embedded));
        if (url != null)
        {
            var link = new { documents = new Dictionary<string, string> { [root + "*"] = url } };
            symbols.AddCustomDebugInformation(module, symbols.GetOrAddGuid(new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A")),
                symbols.GetOrAddBlob(JsonSerializer.SerializeToUtf8Bytes(link)));
        }

        var pdb = new BlobBuilder();
        byte[] checksum = [];
        var id = new PortablePdbBuilder(symbols, metadata.GetRowCounts(), default, blobs =>
        {
            checksum = SHA256.HashData(blobs.SelectMany(blob => blob.GetBytes()).ToArray());
            return BlobContentId.FromHash(checksum);
        }).Serialize(pdb);
        var debug = new DebugDirectoryBuilder();
        if (mismatch == "CodeView") id = new BlobContentId(id.Guid, id.Stamp + 1);
        if (mismatch == "checksum") checksum[0] ^= 1;
        debug.AddCodeViewEntry($@"C:\build\{assembly}.pdb", id, 0x0100);
        debug.AddPdbChecksumEntry("SHA256", [.. checksum]);
        var dll = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(), new MetadataRootBuilder(metadata), new BlobBuilder(),
            debugDirectoryBuilder: debug).Serialize(dll);
        var path = appendTo ?? Path.Combine(_directory.FullName, Guid.NewGuid() + ".nupkg");
        Write(path, idName, prefix + assembly + ".dll", dll);
        Write(Path.ChangeExtension(path, ".snupkg"), idName, pdbPath, pdb, mismatch == "version" ? "2.0.0" : "1.0.0");
        if (tool)
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
            using var stream = archive.CreateEntry(pdbPath).Open();
            pdb.WriteContentTo(stream);
        }
        return path;
    }

    private static void Write(string path, string id, string entry, BlobBuilder content, string version = "1.0.0")
    {
        bool create = !File.Exists(path);
        using var archive = ZipFile.Open(path, create ? ZipArchiveMode.Create : ZipArchiveMode.Update);
        if (create)
        {
            using var spec = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open());
            spec.Write($"<package><metadata><id>{id}</id><version>{version}</version></metadata></package>");
        }
        using var stream = archive.CreateEntry(entry).Open();
        content.WriteContentTo(stream);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
