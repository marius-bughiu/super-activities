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

    internal static void Verify(string package, string commit)
    {
        if (commit.Length != 40 || !commit.All(Uri.IsHexDigit))
            throw new InvalidDataException("Expected a full Git commit for Source Link.");
        var symbols = Path.ChangeExtension(package, ".snupkg");
        if (!File.Exists(symbols)) throw new InvalidDataException($"Missing symbol package {symbols}.");
        using var binaries = ZipFile.OpenRead(package);
        using var archive = ZipFile.OpenRead(symbols);
        if (Identity(binaries) != Identity(archive))
            throw new InvalidDataException($"Symbol package ID or version differs from {package}.");
        var assemblies = binaries.Entries.Where(e => e.FullName.StartsWith("lib/", StringComparison.Ordinal) &&
            e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (assemblies.Length == 0) throw new InvalidDataException($"Missing library in {package}.");
        foreach (var assembly in assemblies)
        {
            var path = Path.ChangeExtension(assembly.FullName, ".pdb");
            var entry = archive.GetEntry(path) ?? throw new InvalidDataException($"Missing {path} in {symbols}.");
            using var dll = Read(assembly);
            using var pe = new PEReader(dll);
            using var image = Read(entry);
            using var provider = MetadataReaderProvider.FromPortablePdbStream(image);
            var pdb = provider.GetMetadataReader();
            VerifyIdentity(pe, pdb.DebugMetadataHeader!, image, entry.Name);
            VerifySources(pdb, commit, entry.Name);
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

    private static void VerifySources(MetadataReader pdb, string commit, string name)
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
            var path = pdb.GetString(pdb.GetDocument(handle).Name).Replace('\\', '/');
            if (!embedded.IsNil)
            {
                VerifyEmbedded(pdb.GetBlobReader(embedded), path, name);
                continue;
            }

            // The common source root also covers obj/ files, which GitHub cannot serve.
            if (!path.StartsWith(root + "src/", StringComparison.Ordinal) ||
                path[root.Length..].Split('/').Any(part => part is "obj" or "bin" or "." or ".." or "") ||
                path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Source must be embedded for {path} in {name}.");
        }
    }

    private static void VerifyEmbedded(BlobReader blob, string path, string name)
    {
        var error = $"Invalid embedded source for {path} in {name}.";
        if (blob.Length <= sizeof(int)) throw new InvalidDataException(error);
        var remaining = blob.ReadInt32();
        if (remaining < 0) throw new InvalidDataException(error);
        if (remaining == 0) return; // A zero header indicates plain source bytes.

        // The size in the header describes the uncompressed document. Keep memory usage
        // independent of that size and read at most one byte beyond the expected end.
        using var input = new EmbeddedInput(blob.ReadBytes(blob.RemainingBytes));
        using var decoder = new DeflateStream(input, CompressionMode.Decompress);
        Span<byte> chunk = stackalloc byte[4096];
        while (remaining > 0)
        {
            int count = decoder.Read(chunk[..Math.Min(chunk.Length, remaining)]);
            if (count == 0) throw new InvalidDataException(error);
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
