using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Super.Audit.Activities;

internal sealed record ProvenancePackage(string? Id, string? Version, string? Sha256, string Signature, string? SignerSha256)
{
    private static readonly ProvenancePackage Unavailable = new(null, null, null, "unavailable", null);
    private static readonly ProvenancePackage Invalid = new(null, null, null, "invalid", null);

    // Only the executor's project directory can identify this job's cache. Service accounts
    // and custom installations need not share the executor's default NuGet folder.
    internal static ProvenancePackage Read(string? projectDirectory, string? processVersion, string? processKey = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectDirectory) || !Path.IsPathFullyQualified(projectDirectory))
                return Unavailable;
            var project = new DirectoryInfo(projectDirectory);
            if (!project.Exists || Linked(project)) return Unavailable;
            DirectoryInfo? root = project;
            if (Is(project.Name, "content")) root = project.Parent;
            else if (project.Parent is { } lib && Is(lib.Name, "lib"))
            {
                if (Linked(lib)) return Unavailable;
                root = lib.Parent;
            }
            if (root == null || Linked(root)) return Unavailable;

            // Standard layout: <id>/<version>[/content or /lib/<tfm>]. ProcessKey is
            // opaque on some hosts, so prefer the actual installed package identity.
            string? deployed = Normalize(processVersion);
            string? version = Normalize(root.Name);
            bool standard = version != null && ValidId(root.Parent?.Name);
            string? id = standard ? root.Parent!.Name : processKey;
            if (!standard) version = deployed;
            if (!ValidId(id) || version == null) return Unavailable;
            string name = $"{id}.{(standard ? root.Name : version)}.nupkg";
            var file = new FileInfo(Path.Combine(root.FullName, name));
            if (!file.Exists) file = new FileInfo(Path.Combine(root.FullName, name.ToLowerInvariant()));
            if (!file.Exists || Linked(file)) return Unavailable;
            if (!string.IsNullOrWhiteSpace(processVersion) && !Is(version, deployed)) return Invalid;

            using var stream = file.OpenRead();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var (packageId, packageVersion) = Identity(archive);
            if (!ValidId(packageId) || !Is(packageId, id) || !Is(packageVersion, version)) return Invalid;

            // An adjacent archive with a plausible name alone is insufficient in a custom
            // extraction folder. Bind it to the actual project without exporting the path.
            var manifest = archive.Entries.Single(entry => IsProject(entry.FullName));
            if (manifest.Length == 0 || !standard && !SameProject(project, manifest)) return Invalid;

            stream.Position = 0;
            using var sha = SHA256.Create();
            string digest = Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
            return SignatureOf(archive, packageId, packageVersion, digest);
        }
        catch (Exception ex) when (!Guard.IsFatal(ex))
        {
            // Diagnostics from the filesystem and parsers can contain paths and document text.
            return ex is IOException or UnauthorizedAccessException ? Unavailable : Invalid;
        }
    }

    private static bool Is(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static bool Linked(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0;
    private static bool ValidId(string? id) => id is { Length: > 0 and <= 100 } &&
        Regex.IsMatch(id, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z");

    // NuGet strips build metadata and a zero fourth component when constructing cache paths.
    private static string? Normalize(string? value)
    {
        if (value is not { Length: > 0 and <= 128 } ||
            !Regex.IsMatch(value, @"\A[0-9]+(?:\.[0-9]+){0,3}(?:-[a-zA-Z0-9.-]+)?(?:\+[a-zA-Z0-9.-]+)?\z"))
            return null;
        var parts = value.Split('+', 2)[0].Split('-', 2);
        if (!System.Version.TryParse(parts[0].Contains('.') ? parts[0] : parts[0] + ".0", out var number)) return null;
        string core = number.Build < 0 ? number + ".0" : number.ToString(number.Revision > 0 ? 4 : 3);
        return parts.Length == 1 ? core : core + "-" + parts[1];
    }

    private static (string Id, string Version) Identity(ZipArchive archive)
    {
        var spec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase) &&
                                               !e.FullName.Contains('/') && !e.FullName.Contains('\\'));
        using var reader = XmlReader.Create(new MemoryStream(Bytes(spec, 1024 * 1024)), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        });
        var root = XElement.Load(reader);
        if (root.Name.LocalName != "package") throw new InvalidDataException();
        var ns = root.Name.Namespace;
        var metadata = root.Elements(ns + "metadata").Single();
        string id = metadata.Elements(ns + "id").Single().Value.Trim();
        string version = metadata.Elements(ns + "version").Single().Value.Trim();
        return (id, Normalize(version) ?? throw new InvalidDataException());
    }

    private static bool IsProject(string path)
    {
        path = path.Replace('\\', '/');
        return Is(path, "content/project.json") || Is(path, "project.json") || Is(path, "lib/net45/project.json");
    }

    private static bool SameProject(DirectoryInfo directory, ZipArchiveEntry entry)
    {
        var file = new FileInfo(Path.Combine(directory.FullName, "project.json"));
        if (!file.Exists || Linked(file) || file.Length != entry.Length) return false;
        var packed = Bytes(entry, 4 * 1024 * 1024);
        using var stream = file.OpenRead();
        using var sha = SHA256.Create();
        return sha.ComputeHash(stream).AsSpan().SequenceEqual(SHA256.HashData(packed));
    }

    private static ProvenancePackage SignatureOf(ZipArchive archive, string id, string version, string digest)
    {
        try
        {
            var entry = archive.Entries.SingleOrDefault(e => Is(e.FullName, ".signature.p7s"));
            if (entry == null) return new(id, version, digest, "unsigned", null);
            if (entry.FullName != ".signature.p7s") throw new InvalidDataException();

            // A NuGet package has one primary CMS signer (author or repository). The
            // certificate collection can also contain unrelated chain and timestamp certs.
            var cms = new SignedCms();
            cms.Decode(Bytes(entry, 1024 * 1024));
            if (cms.SignerInfos.Count != 1) throw new InvalidDataException();
            using var certificate = cms.SignerInfos[0].Certificate ?? throw new InvalidDataException();
            string signer = certificate.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
            return new(id, version, digest, "signed-unverified", signer);
        }
        catch (Exception ex) when (!Guard.IsFatal(ex))
        {
            return new(id, version, digest, "invalid", null);
        }
    }

    private static byte[] Bytes(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length > limit) throw new InvalidDataException();
        var bytes = new byte[(int)entry.Length];
        using var input = entry.Open();
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = input.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) throw new InvalidDataException();
            offset += read;
        }
        if (input.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }
}
