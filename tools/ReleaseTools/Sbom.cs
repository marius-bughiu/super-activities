using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using CycloneDX;
using CycloneDX.Json;
using CycloneDX.Models;
using NuGet.Versioning;

namespace ReleaseTools;

internal static class Sbom
{
    internal static void Generate(string package, string assets, string output, string? siblings = null)
    {
        using var stream = File.OpenRead(package);
        var digest = SHA256.HashData(stream);
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var metadata = Metadata(archive);
        var ns = metadata.Name.Namespace;
        var name = metadata.Element(ns + "id")!.Value;
        var root = Library(name, metadata.Element(ns + "version")!.Value);
        if (metadata.Element(ns + "packageTypes")?.Elements(ns + "packageType")
            .Any(type => (string?)type.Attribute("name") == "DotnetTool") == true)
            root.Type = Component.Classification.Application;
        root.Hashes = [Checksum(digest)];
        if (metadata.Element(ns + "license") is { } license && (string?)license.Attribute("type") == "expression")
            root.Licenses = [new LicenseChoice { Expression = license.Value }];

        using var restore = JsonDocument.Parse(File.ReadAllText(assets));
        var project = restore.RootElement.GetProperty("project");
        if (project.GetProperty("restore").GetProperty("projectName").GetString() != name)
            throw new InvalidDataException($"Wrong restore for {name}.");
        // Shipping projects target a single framework. Fail if that changes rather than losing a group.
        var framework = project.GetProperty("frameworks").EnumerateObject().Single().Name;
        var target = restore.RootElement.GetProperty("targets").GetProperty(framework);
        var direct = Dependencies(metadata, framework);
        // The archive of a tool contains its libraries, and the nuspec does not name them.
        if (root.Type == Component.Classification.Application)
            direct = References(project.GetProperty("frameworks").GetProperty(framework));

        var bom = new Bom
        {
            SpecVersion = SpecificationVersion.v1_6,
            SerialNumber = Serial(digest),
            Version = 1,
            Metadata = new Metadata { Component = root },
            Components = [],
            Dependencies = []
        };
        var children = AddLibraries(bom, target, direct, framework, siblings ?? Path.GetDirectoryName(Path.GetFullPath(package))!);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            var path = entry.FullName;
            if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (path.Split('/').Any(s => s is "" or "." or "..") || path.Contains('\\') || path.Contains(':')
                || path.Any(char.IsControl) || !paths.Add(path))
                throw new InvalidDataException($"Invalid or duplicate DLL path {path}.");
            using var dll = entry.Open();
            var file = new Component
            {
                Type = Component.Classification.File, Name = path, BomRef = "file:" + path,
                Hashes = [Checksum(SHA256.HashData(dll))]
            };
            bom.Components.Add(file);
            children.Add(new Dependency { Ref = file.BomRef });
        }
        if (paths.Count == 0) throw new InvalidDataException($"No DLLs in {package}.");
        bom.Dependencies.Add(new Dependency { Ref = root.BomRef, Dependencies = children });
        var json = Serializer.Serialize(bom);
        var validation = Validator.Validate(json, bom.SpecVersion);
        if (!validation.Valid)
            throw new InvalidDataException("Invalid CycloneDX inventory. " + string.Join(" ", validation.Messages));
        File.WriteAllText(output, json);
    }

    private static XElement Metadata(ZipArchive archive)
    {
        using var spec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).Open();
        var xml = XElement.Load(spec);
        return xml.Element(xml.Name.Namespace + "metadata") ?? throw new InvalidDataException("Missing package metadata.");
    }

    private static Dictionary<string, string> Dependencies(XElement metadata, string framework)
    {
        var ns = metadata.Name.Namespace;
        var deps = metadata.Element(ns + "dependencies");
        var group = deps?.Elements(ns + "group").SingleOrDefault() ?? deps;
        if (group?.Attribute("targetFramework") is { } tfm && tfm.Value != framework)
            throw new InvalidDataException($"Expected dependencies for {framework} in {metadata.Element(ns + "id")?.Value}.");
        return (group?.Elements(ns + "dependency") ?? []).ToDictionary(
            d => d.Attribute("id")!.Value, d => d.Attribute("version")!.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> References(JsonElement framework) =>
        !framework.TryGetProperty("dependencies", out var references) ? [] : references.EnumerateObject()
            .Where(item => item.Value.GetProperty("target").GetString() == "Package" &&
                !(item.Value.TryGetProperty("suppressParent", out var hidden) && hidden.GetString() == "All"))
            .ToDictionary(item => item.Name, item => item.Value.GetProperty("version").GetString()!, StringComparer.OrdinalIgnoreCase);

    // Transitive project nodes have placeholder versions too. Read the actual minimum
    // from the packed parent rather than the newest tag or the current project version.
    private static string? SiblingPin(string directory, Component parent, string framework, string id)
    {
        var file = $"{parent.Name}.{parent.Version}.nupkg";
        if (file.Contains('/') || file.Contains('\\') || file.Contains(':'))
            throw new InvalidDataException($"Invalid sibling file name {file}.");
        using var archive = ZipFile.OpenRead(Path.Combine(directory, file));
        var metadata = Metadata(archive);
        var ns = metadata.Name.Namespace;
        if ((string?)metadata.Element(ns + "id") != parent.Name || (string?)metadata.Element(ns + "version") != parent.Version)
            throw new InvalidDataException($"Wrong package identity for {file}.");
        return Dependencies(metadata, framework).GetValueOrDefault(id);
    }

    private static List<Dependency> AddLibraries(Bom bom, JsonElement target, Dictionary<string, string> direct,
        string framework, string siblings)
    {
        // Start at the packed dependencies. Restore also includes host assemblies and build-only tools.
        var nodes = target.EnumerateObject().ToDictionary(p => p.Name.Split('/')[0], StringComparer.OrdinalIgnoreCase);
        var visited = new Dictionary<string, Component>(StringComparer.OrdinalIgnoreCase);
        Dependency Visit(string id, Component? parent)
        {
            if (visited.TryGetValue(id, out var seen)) return new Dependency { Ref = seen.BomRef };
            if (!nodes.TryGetValue(id, out var node))
                throw new InvalidDataException($"Cannot resolve {id} in the locked package graph.");
            var parts = node.Name.Split('/');
            var version = parts[1];
            if (node.Value.GetProperty("type").GetString() == "project")
            {
                version = direct.GetValueOrDefault(id) ?? (parent == null ? null : SiblingPin(siblings, parent, framework, id));
                if (version == null || !NuGetVersion.TryParse(version, out _))
                    throw new InvalidDataException($"Missing release version for sibling {id}.");
            }
            else if (direct.TryGetValue(id, out var requirement) &&
                     !VersionRange.Parse(requirement).Satisfies(NuGetVersion.Parse(version)))
                throw new InvalidDataException($"Resolved {id} {version} does not satisfy {requirement}.");
            var component = Library(parts[0], version);
            visited.Add(id, component);
            bom.Components.Add(component);
            var dependencies = node.Value.TryGetProperty("dependencies", out var inner)
                ? inner.EnumerateObject().Select(d => d.Name).Order(StringComparer.Ordinal).Select(child => Visit(child, component)).ToList()
                : [];
            bom.Dependencies.Add(new Dependency { Ref = component.BomRef, Dependencies = dependencies });
            return new Dependency { Ref = component.BomRef };
        }
        return direct.Keys.Order(StringComparer.Ordinal).Select(id => Visit(id, null)).ToList();
    }

    private static Component Library(string id, string version)
    {
        var purl = $"pkg:nuget/{id}@{Uri.EscapeDataString(version)}";
        return new Component
        {
            Name = id, Version = version, Type = Component.Classification.Library, Purl = purl, BomRef = purl
        };
    }

    private static Hash Checksum(byte[] digest) =>
        new() { Alg = Hash.HashAlgorithm.SHA_256, Content = Convert.ToHexStringLower(digest) };

    // CycloneDX requires a UUID URN for attestation. Make it stable for the same archive.
    private static string Serial(byte[] digest)
    {
        var bytes = digest[..16];
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80); // UUIDv8
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return $"urn:uuid:{new Guid(bytes, bigEndian: true):D}";
    }
}
