using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace ReleaseTools;

internal static class Symbols
{
    // Portable PDB custom debug information kinds defined by the .NET runtime.
    private static readonly Guid SourceLink = new("CC110556-A091-4D38-9FEC-25AB9A351A6A");
    private static readonly Guid EmbeddedSource = new("0E8A571B-6926-466E-B4AD-8AB04611F5FE");
    private static readonly Guid Sha1 = new("FF1816EC-AA5E-4D10-87F7-6F4963833460");
    private static readonly Guid Sha256 = new("8829D00F-11B8-4213-878B-770E8597AC16");

    internal static void Verify(string package, string commit, Func<string, byte[]>? readSource = null)
    {
        if (commit.Length != 40 || !commit.All(Uri.IsHexDigit))
            throw new InvalidDataException("Expected a full Git commit for Source Link.");
        var symbols = Path.ChangeExtension(package, ".snupkg");
        if (!File.Exists(symbols)) throw new InvalidDataException($"Missing symbol package {symbols}.");
        using var binaries = ZipFile.OpenRead(package);
        using var archive = ZipFile.OpenRead(symbols);
        var identity = Identity(binaries);
        if (identity != Identity(archive))
            throw new InvalidDataException($"Symbol package ID or version differs from {package}.");
        bool tool = identity.Id == "M.Super.Cli";
        string prefix = tool ? "tools/net10.0/any/" : "lib/";
        var assemblies = binaries.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal) &&
            e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            // The tool also ships libraries of others, without their symbols. check-docs.py has the exact list.
            (!tool || e.Name.StartsWith("Super.", StringComparison.OrdinalIgnoreCase))).ToArray();
        if (assemblies.Length == 0) throw new InvalidDataException($"Missing library in {package}.");
        foreach (var assembly in assemblies)
        {
            var path = Path.ChangeExtension(assembly.FullName, ".pdb");
            var entry = archive.GetEntry(path) ?? throw new InvalidDataException($"Missing {path} in {symbols}.");
            using var dll = Read(assembly);
            using var pe = new PEReader(dll);
            using var image = Read(entry);
            if (tool)
            {
                // PackAsTool also ships a PDB beside the installed command.
                var packed = binaries.GetEntry(path) ?? throw new InvalidDataException($"Missing {path} in {package}.");
                using var copy = Read(packed);
                if (image.Length != copy.Length || !image.GetBuffer().AsSpan(0, checked((int)image.Length))
                        .SequenceEqual(copy.GetBuffer().AsSpan(0, checked((int)copy.Length))))
                    throw new InvalidDataException($"Tool PDB {path} differs from {symbols}.");
            }
            using var provider = MetadataReaderProvider.FromPortablePdbStream(image);
            var pdb = provider.GetMetadataReader();
            VerifyIdentity(pe, pdb.DebugMetadataHeader!, image, entry.Name);
            VerifySources(pdb, commit, entry.Name, readSource ?? (path => ReadCommitFile(commit, path)));
        }
    }

    private static (string Id, string Version) Identity(ZipArchive package)
    {
        var spec = package.Entries.Single(entry => entry.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var stream = spec.Open();
        var root = XElement.Load(stream);
        var ns = root.Name.Namespace;
        var metadata = root.Element(ns + "metadata");
        var id = (string?)metadata?.Element(ns + "id");
        var version = (string?)metadata?.Element(ns + "version");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
            throw new InvalidDataException($"Missing package ID or version in {spec.FullName}.");
        return (id, version);
    }

    // The metadata readers need seekable streams. Never load a package assembly into the verifier.
    private static MemoryStream Read(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        var stream = new MemoryStream();
        input.CopyTo(stream);
        stream.Position = 0;
        return stream;
    }

    private static void VerifyIdentity(PEReader pe, DebugMetadataHeader header, MemoryStream image, string name)
    {
        var entries = pe.ReadDebugDirectory();
        var entry = entries.SingleOrDefault(e => e.IsPortableCodeView);
        if (!entry.IsPortableCodeView) throw new InvalidDataException($"No portable CodeView entry for {name}.");
        var codeView = pe.ReadCodeViewDebugDirectoryData(entry);
        var id = new BlobContentId(header.Id);
        if (codeView.Age != 1 || codeView.Guid != id.Guid || entry.Stamp != id.Stamp ||
            Path.GetFileName(codeView.Path.Replace('\\', '/')) != name)
            throw new InvalidDataException($"{name} does not match the assembly's CodeView entry.");

        // NuGet's symbol server requires a PDB checksum. The PE/COFF spec excludes the PDB's
        // own 20-byte identity by substituting zeroes when computing it.
        var record = entries.SingleOrDefault(e => e.Type == DebugDirectoryEntryType.PdbChecksum);
        if (record.Type != DebugDirectoryEntryType.PdbChecksum)
            throw new InvalidDataException($"Missing assembly checksum for {name}.");
        var expected = pe.ReadPdbChecksumDebugDirectoryData(record);
        using var hash = IncrementalHash.CreateHash(new HashAlgorithmName(expected.AlgorithmName));
        var content = image.GetBuffer().AsSpan(0, checked((int)image.Length));
        hash.AppendData(content[..header.IdStartOffset]);
        hash.AppendData(new byte[header.Id.Length]);
        hash.AppendData(content[(header.IdStartOffset + header.Id.Length)..]);
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(expected.Checksum.AsSpan()))
            throw new InvalidDataException($"Incorrect checksum for {name}.");
    }

    private static byte[] ReadCommitFile(string commit, string path)
    {
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            ArgumentList = { "cat-file", "blob", $"{commit}:{path}" },
            RedirectStandardOutput = true
        })!;
        using var bytes = new MemoryStream();
        git.StandardOutput.BaseStream.CopyTo(bytes);
        git.WaitForExit();
        if (git.ExitCode != 0) throw new InvalidDataException($"Missing source {path} at {commit}.");
        return bytes.ToArray();
    }

    private static void VerifySources(MetadataReader pdb, string commit, string name, Func<string, byte[]> readSource)
    {
        var module = MetadataTokens.EntityHandle(TableIndex.Module, 1);
        var link = Information(pdb, module, SourceLink);
        if (link.IsNil || pdb.Documents.Count == 0)
            throw new InvalidDataException($"Missing Source Link or documents in {name}.");
        using var json = JsonDocument.Parse(pdb.GetBlobBytes(link));
        var maps = json.RootElement.GetProperty("documents").EnumerateObject().ToArray();
        var expected = $"https://raw.githubusercontent.com/marius-bughiu/super-activities/{commit}/*";
        if (maps.Length != 1 || maps[0].Value.GetString() != expected)
            throw new InvalidDataException($"Expected Source Link to {expected} in {name}.");
        var pattern = maps[0].Name.Replace('\\', '/');
        if (!pattern.EndsWith("/*", StringComparison.Ordinal) || pattern[..^1].Contains('*'))
            throw new InvalidDataException($"Unexpected Source Link root in {name}.");
        var root = pattern[..^1];

        foreach (var handle in pdb.Documents)
        {
            var embedded = Information(pdb, handle, EmbeddedSource);
            var document = pdb.GetDocument(handle);
            var path = pdb.GetString(document.Name).Replace('\\', '/');
            // The common source root also covers obj/ files, which GitHub cannot serve.
            if (embedded.IsNil && (!path.StartsWith(root + "src/", StringComparison.Ordinal) ||
                path[root.Length..].Split('/').Any(part => part is "obj" or "bin" or "." or ".." or "") ||
                path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Source must be embedded for {path} in {name}.");

            var algorithm = pdb.GetGuid(document.HashAlgorithm);
            using var hash = IncrementalHash.CreateHash(algorithm == Sha256 ? HashAlgorithmName.SHA256
                : algorithm == Sha1 ? HashAlgorithmName.SHA1
                : throw new InvalidDataException($"Missing or unsupported source checksum for {path} in {name}."));
            if (embedded.IsNil)
            {
                hash.AppendData(readSource(path[root.Length..]));
            }
            else
            {
                HashEmbedded(pdb.GetBlobReader(embedded), hash, path, name);
            }
            if (!hash.GetHashAndReset().AsSpan().SequenceEqual(pdb.GetBlobBytes(document.Hash)))
                throw new InvalidDataException($"Incorrect source checksum for {path} in {name}.");
        }
    }

    private static void HashEmbedded(BlobReader blob, IncrementalHash hash, string path, string name)
    {
        var error = $"Invalid embedded source for {path} in {name}.";
        if (blob.Length < sizeof(int)) throw new InvalidDataException(error);
        var remaining = blob.ReadInt32();
        if (remaining < 0) throw new InvalidDataException(error);
        if (remaining == 0) // Plain source, including the empty document.
            hash.AppendData(blob.ReadBytes(blob.RemainingBytes));
        else
            HashCompressed(blob, remaining, hash, error);
    }

    private static void HashCompressed(BlobReader blob, int remaining, IncrementalHash hash, string error)
    {
        // The size in the header describes the uncompressed document. Keep memory usage
        // independent of that size and read at most one byte beyond the expected end.
        using var input = new EmbeddedInput(blob.ReadBytes(blob.RemainingBytes));
        using var decoder = new DeflateStream(input, CompressionMode.Decompress);
        Span<byte> chunk = stackalloc byte[4096];
        while (remaining > 0)
        {
            int count = decoder.Read(chunk[..Math.Min(chunk.Length, remaining)]);
            if (count == 0) throw new InvalidDataException(error);
            hash.AppendData(chunk[..count]);
            remaining -= count;
        }
        if (decoder.ReadByte() != -1) throw new InvalidDataException(error);
    }

    // DeflateStream can treat input EOF as success even when the final block is incomplete.
    // A complete stream signals its own end without asking for more compressed bytes.
    private sealed class EmbeddedInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            RequireData(base.Read(buffer, offset, count), count);

        public override int Read(Span<byte> buffer) => RequireData(base.Read(buffer), buffer.Length);

        private static int RequireData(int read, int requested) => read == 0 && requested > 0
            ? throw new InvalidDataException("Unexpected end of compressed embedded source.")
            : read;
    }

    private static BlobHandle Information(MetadataReader reader, EntityHandle parent, Guid kind) =>
        reader.GetCustomDebugInformation(parent).Select(reader.GetCustomDebugInformation)
            .Where(item => reader.GetGuid(item.Kind) == kind).Select(item => item.Value).SingleOrDefault();
}
