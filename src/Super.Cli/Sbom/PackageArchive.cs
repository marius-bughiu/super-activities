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

    internal static InventoryPackage Read(string file, IReadOnlyList<string> dependencies, bool spdx = false) =>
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
            foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(EntryPath, StringComparer.Ordinal))
            {
                var path = EntryPath(entry);
                ValidatePath(path);
                if (files.Count > 0 && files[^1].Path == path) throw new InvalidDataException();
                files.Add(Assembly(entry, path));
            }

            return new(Required("id"), Required("version"), digest, signed ? "signed-unverified" : "unsigned",
                type == "expression" ? value : null, type == "file" ? value : null,
                files, dependencies.Order(StringComparer.Ordinal).ToArray())
            {
                Verification = spdx && files.Count > 0 ? Verification(archive, files) : null
            };
        });

    // SPDX 2.3 §7.9 covers the complete uncompressed package, even though
    // the file inventory itself only lists DLLs. Preserve duplicate hashes.
    private static VerificationCode Verification(ZipArchive archive, List<AssemblyFile> files)
    {
        string[] extensions = [".spdx", ".spdx.json", ".spdx.yaml", ".spdx.yml", ".spdx.rdf", ".spdx.xml"];
        var excluded = new List<string>();
        var hashes = files.Select(f => f.Sha1).ToList();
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
            hashes.Add(Convert.ToHexStringLower(SHA1.HashData(stream)));
        }
        hashes.Sort(StringComparer.Ordinal);
        excluded.Sort(StringComparer.Ordinal);
        var digest = SHA1.HashData(Encoding.ASCII.GetBytes(string.Concat(hashes)));
        return new(Convert.ToHexStringLower(digest), excluded);
    }

    internal static (string ProjectJson, string? Framework) ReadProject(string file) =>
        Inspect(file, hash: false, (archive, metadata, _) =>
        {
            var entry = archive.Entries.Single(e =>
                EntryPath(e).Equals("content/project.json", StringComparison.OrdinalIgnoreCase) ||
                EntryPath(e).Equals("project.json", StringComparison.OrdinalIgnoreCase));
            using var reader = new StreamReader(new MemoryStream(Bytes(entry, MaxManifestBytes)), new UTF8Encoding(false, true));

            // UiPath CLI 1.208 omits dotNetVersion from packed .NET 8 manifests.
            // Projects without dependencies can also lack a nuspec framework group.
            XNamespace ns = metadata.Name.Namespace;
            var groups = metadata.Elements(ns + "dependencies").Elements(ns + "group")
                .Select(g => ((string?)g.Attribute("targetFramework"))?.Trim())
                .Where(f => !string.IsNullOrEmpty(f));
            var libraries = archive.Entries.Select(EntryPath)
                .Where(p => p.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) &&
                            p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Split('/', 3)).Where(p => p.Length == 3 && p[1].Length > 0)
                .Select(p => p[1]);
            // A Windows package can use net8.0-windows7.0 in the group and
            // net8.0 in lib/. Both point to the same project .NET version.
            var frameworks = groups.Concat(libraries).Select(f => NormalizeFramework(f!)).ToArray();
            if (frameworks.Select(f => f.Split('-')[0]).Distinct().Skip(1).Any())
                throw new InvalidDataException();
            var qualified = frameworks.Where(f => f.Contains('-')).Distinct().SingleOrDefault();
            return (reader.ReadToEnd(), qualified ?? frameworks.FirstOrDefault());
        });

    private static string NormalizeFramework(string hint)
    {
        // NuGet can write the long name in the nuspec and the short TFM in lib/.
        // Preserve any OS qualifier so platform and version conflicts still surface.
        var parts = hint.ToLowerInvariant().Split('-', 2);
        var framework = parts[0].Replace(", ", ",", StringComparison.Ordinal) switch
        {
            ".netframework4.6.1" or ".netframework,version=v4.6.1" => "net461",
            ".netcoreapp6.0" or ".netcoreapp,version=v6.0" => "net6.0",
            ".netcoreapp8.0" or ".netcoreapp,version=v8.0" => "net8.0",
            ".netcoreapp10.0" or ".netcoreapp,version=v10.0" => "net10.0",
            _ => parts[0]
        };
        return parts.Length == 1 ? framework : framework + "-" + parts[1];
    }

    private static T Inspect<T>(string file, bool hash, Func<ZipArchive, XElement, string?, T> inspect)
    {
        try
        {
            using var stream = File.OpenRead(file);
            string? digest = hash ? Convert.ToHexStringLower(SHA256.HashData(stream)) : null;
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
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
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // XML, ZIP and file errors can contain private paths or document content.
            throw new InvalidDataException(hash
                ? "Unable to inventory the NuGet archive. Check the package and its manifest."
                : "Expected a UiPath archive with a NuGet manifest and one project.json.");
        }
    }

    private static string EntryPath(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    private static void ValidatePath(string path)
    {
        if (path.Split('/').Any(s => s is "" or "." or "..") || path.Contains(':') || path.Any(char.IsControl))
            throw new InvalidDataException();
    }

    private static byte[] Bytes(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length > limit) throw new InvalidDataException();
        using var stream = entry.Open();
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)entry.Length);
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    private static AssemblyFile Assembly(ZipArchiveEntry entry, string path)
    {
        // Inspect one decompressed image at a time. Never load a package assembly.
        var image = Bytes(entry, MaxAssemblyBytes);
        string name = Path.GetFileName(path);
        string? version = null;
        try
        {
            using var pe = new PEReader(new MemoryStream(image, writable: false));
            if (pe.HasMetadata && pe.GetMetadataReader() is { IsAssembly: true } metadata)
            {
                var definition = metadata.GetAssemblyDefinition();
                name = metadata.GetString(definition.Name);
                version = definition.Version.ToString();
            }
        }
        catch (BadImageFormatException)
        {
            // Non-PE payloads with a DLL extension still belong in the inventory.
        }
        return new(path, name, version, Convert.ToHexStringLower(SHA256.HashData(image)),
            Convert.ToHexStringLower(SHA1.HashData(image))); // SPDX 2.3 file checksums include SHA-1.
    }
}
