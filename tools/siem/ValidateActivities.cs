#:property PublishAot=false
// dotnet run --file ValidateActivities.cs -- packages.json package-directory
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

if (args.Length != 2) throw new ArgumentException("Expected a manifest and a package directory.");
var fixtures = JsonSerializer.Deserialize<Fixture[]>(File.ReadAllText(args[0]), new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
});
if (fixtures is not { Length: > 0 } || fixtures.Any(item => item == null || item.Types.Count == 0))
    throw new InvalidDataException("Expected a nonempty activity fixture.");

// One package can supply multiple assemblies. Verify the archive before reading any of them.
foreach (var package in fixtures.GroupBy(item => (item.Id, item.Version)))
{
    var (id, version) = package.Key;
    string name = id.ToLowerInvariant();
    string fileName = $"{name}.{version}.nupkg";
    string filePath = Path.Combine(args[1], fileName);
    if (!File.Exists(filePath)) filePath = Path.Combine(args[1], name, version, fileName);
    using var file = File.OpenRead(filePath);
    string digest = Convert.ToHexStringLower(SHA256.HashData(file));
    if (package.Any(item => item.Sha256 != digest))
        throw new InvalidDataException($"{fileName} SHA-256 mismatch.");
    file.Position = 0;
    using var zip = new ZipArchive(file, ZipArchiveMode.Read);
    using var nuspec = zip.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
    var metadata = XDocument.Load(nuspec).Root!.Elements().Single(e => e.Name.LocalName == "metadata");
    string Value(string key) => metadata.Elements().Single(e => e.Name.LocalName == key).Value;
    if (Value("id") != id || Value("version") != version)
        throw new InvalidDataException($"{fileName} package identity mismatch.");

    foreach (var item in package)
    {
        var entry = zip.Entries.SingleOrDefault(e => e.FullName == item.Path)
            ?? throw new InvalidDataException($"{fileName} is missing {item.Path}.");
        using var data = entry.Open();
        using var image = new MemoryStream();
        data.CopyTo(image);
        image.Position = 0;
        using var pe = new PEReader(image);
        var reader = pe.GetMetadataReader();
        if (reader.GetString(reader.GetAssemblyDefinition().Name) != item.Assembly)
            throw new InvalidDataException($"{item.Path} does not declare {item.Assembly}.");

        var names = reader.TypeDefinitions.Select(handle => reader.GetTypeDefinition(handle))
            .Where(type => (type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public)
            .Select(type => reader.GetString(type.Namespace) + "." + reader.GetString(type.Name))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var type in item.Types.Keys)
            if (!names.Contains(type))
                throw new InvalidDataException($"{item.Path} is missing public type {type}.");
        Console.WriteLine($"Verified {id} {version} at {item.Path} ({item.Types.Count} public type definitions).");
    }
}

record Fixture(string Id, string Version, string Sha256, string Assembly, string Path, Dictionary<string, string?> Types);
