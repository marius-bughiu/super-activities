using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Super.Extensions;

namespace Super.Cli.Sbom;

internal static class PackageArchive
{
    private const int MaxManifestBytes = 32 * 1024 * 1024;
    private const int MaxAssemblyBytes = 512 * 1024 * 1024;
    internal const int MaxEntries = 100_000;
    // Assemblies compress well. A small archive must not keep the tool busy for hours.
    private const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;

    // Only SPDX supplies a SHA-1 function. Other formats never compute one.
    internal static InventoryPackage Read(string file, IReadOnlyList<string> dependencies,
        Func<Stream, string>? sha1 = null) =>
        Inspect<InventoryPackage>(file, hash: true, (archive, metadata, digest) =>
        {
            XNamespace ns = metadata.Name.Namespace;
            string Required(string name)
            {
                string text = metadata.Elements(ns + name).Single().Value.Trim();
                return text.Length == 0 ? throw new InvalidDataException() : text;
            }

            var license = metadata.Elements(ns + "license").SingleOrDefault();
            string? type = ((string?)license?.Attribute("type"))?.Trim().ToLowerInvariant();
            string? value = license?.Value.Trim();
            if (string.IsNullOrEmpty(value)) value = null;
            bool signed = archive.Entries.Any(e => e.FullName.Equals(".signature.p7s", StringComparison.OrdinalIgnoreCase));
            var files = new List<AssemblyFile>();
            long total = 0;
            foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(EntryPath, StringComparer.Ordinal))
            {
                var path = EntryPath(entry);
                ValidatePath(path);
                if (files.Count > 0 && files[^1].Path == path) throw new InvalidDataException();
                if ((total += entry.Length) > MaxTotalBytes) throw new InvalidDataException();
                files.Add(Assembly(entry, path, sha1));
            }

            return new(Required("id"), Required("version"), digest, signed ? "signed-unverified" : "unsigned",
                type == "expression" ? value : null, type == "file" ? value : null,
                files, dependencies.Order(StringComparer.Ordinal).ToArray())
            {
                ArchiveFile = file,
                IsAutomation = archive.Entries.Any(IsProject),
                Verification = sha1 != null && files.Count > 0 ? Verification(archive, files, sha1) : null
            };
        });

    // SPDX 2.3 §7.9 covers the complete uncompressed package, even though
    // the file inventory itself only lists DLLs. Preserve duplicate hashes.
    private static VerificationCode Verification(ZipArchive archive, List<AssemblyFile> files, Func<Stream, string> sha1)
    {
        string[] extensions = [".spdx", ".spdx.json", ".spdx.yaml", ".spdx.yml", ".spdx.rdf", ".spdx.xml"];
        var excluded = new List<string>();
        var hashes = files.Select(f => f.Sha1!).ToList();
        foreach (var entry in archive.Entries)
        {
            string path = EntryPath(entry);
            if (path.EndsWith('/') || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (extensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
            {
                ValidatePath(path);
                excluded.Add("./" + path);
                continue;
            }
            using var stream = entry.Open();
            hashes.Add(sha1(stream));
        }
        hashes.Sort(StringComparer.Ordinal);
        excluded.Sort(StringComparer.Ordinal);
        return new(sha1(new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(hashes)))), excluded);
    }

    internal static Automation ReadProject(string file, string? runtime = null) =>
        Inspect(file, hash: false, (archive, metadata, _) =>
        {
            var entry = archive.Entries.Single(IsProject);
            using var reader = new StreamReader(new MemoryStream(Bytes(entry, MaxManifestBytes)), new UTF8Encoding(false, true));
            return Automation.Parse(reader.ReadToEnd(), runtime, archive: file, targets: Targets(archive, metadata));
        });

    internal static PackageTargets Targets(ZipArchive archive, XElement metadata) => new(metadata, archive.Entries.Select(EntryPath)
        .Where(p => p.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(p => p.Split('/', 3)).Where(p => p.Length == 3 && p[1].Length > 0)
        .Select(p => p[1]));

    // hash: Whether the caller needs the checksum of the archive
    internal static T Inspect<T>(string file, bool hash, Func<ZipArchive, XElement, string?, T> inspect)
    {
        try
        {
            using var stream = File.OpenRead(file);
            string? digest = hash ? Convert.ToHexStringLower(SHA256.HashData(stream)) : null;
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries) throw new InvalidDataException();
            var manifest = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)
                                                      && !EntryPath(e).Contains('/'));
            using var reader = XmlReader.Create(new MemoryStream(Bytes(manifest, MaxManifestBytes)), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxManifestBytes
            });
            var root = XElement.Load(reader);
            if (root.Name.LocalName != "package") throw new InvalidDataException();
            return inspect(archive, root.Elements(root.Name.Namespace + "metadata").Single(), digest);
        }
        catch (Exception ex) when (ex is not CryptographicException && !ExceptionGuard.IsFatal(ex))
        {
            // XML, ZIP and file errors can contain private paths or document content.
            // A hash refused by the operating system isn't a fault in the archive.
            throw new InvalidDataException(hash
                ? "Unable to inventory the NuGet archive. Check the package and its manifest."
                : "Expected a UiPath archive with a NuGet manifest and one project.json.");
        }
    }

    private static bool IsProject(ZipArchiveEntry entry) => EntryPath(entry).ToLowerInvariant() is "content/project.json" or "project.json";

    internal static string EntryPath(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    private static void ValidatePath(string path)
    {
        if (path.Split('/').Any(s => s is "" or "." or "..") || path.Contains(':') || path.Any(char.IsControl))
            throw new InvalidDataException();
    }

    /// <summary>The content of an entry. An entry that is larger than the limit or than it claims is refused.</summary>
    internal static byte[] Bytes(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length > limit) throw new InvalidDataException();
        using var stream = entry.Open();
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)entry.Length);
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    private static AssemblyFile Assembly(ZipArchiveEntry entry, string path, Func<Stream, string>? sha1)
    {
        // Inspect one decompressed image at a time. Never load a package assembly.
        var image = Bytes(entry, MaxAssemblyBytes);
        string name = Path.GetFileName(path);
        string? version = null;
        var capabilities = Capabilities.None;
        try
        {
            using var pe = new PEReader(new MemoryStream(image, writable: false));
            if (!pe.HasMetadata) capabilities = Capabilities.Native;
            else if (pe.GetMetadataReader() is { IsAssembly: true } metadata)
            {
                var definition = metadata.GetAssemblyDefinition();
                name = metadata.GetString(definition.Name);
                version = definition.Version.ToString();
                capabilities = AssemblyCapabilities.Read(metadata);
            }
        }
        catch (BadImageFormatException)
        {
            // Non-PE payloads with a DLL extension still belong in the inventory.
            capabilities = Capabilities.Unreadable;
        }
        return new(path, name, version, Convert.ToHexStringLower(SHA256.HashData(image)),
            sha1?.Invoke(new MemoryStream(image, writable: false))) { Capabilities = capabilities };
    }
}
