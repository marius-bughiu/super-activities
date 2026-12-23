using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Cli.Sbom;

internal static class SbomWriter
{
    private static readonly JsonSerializerOptions Output = new() { WriteIndented = true, NewLine = "\n" };

    internal static byte[] Write(Inventory inventory, BomFormat format)
    {
        var packages = inventory.Packages.OrderBy(p => p.Purl, StringComparer.Ordinal)
            .Prepend(inventory.Root).Select(Normalize).ToArray();
        var references = packages.Select(Reference).ToHashSet(StringComparer.Ordinal);
        if (references.Count != packages.Length || packages.Any(p => !references.IsSupersetOf(p.Dependencies)))
            throw new InvalidDataException("Duplicate package or unresolved dependency in inventory.");

        var timestamp = inventory.Timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var document = format switch
        {
            BomFormat.CycloneDx16 => CycloneDx(packages, timestamp, "1.6"),
            BomFormat.CycloneDx17 => CycloneDx(packages, timestamp, "1.7"),
            BomFormat.Spdx23 => Spdx(packages, timestamp),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        // Derive a UUIDv8 from the complete, ordered document before adding its own identifier.
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document));
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        document[format == BomFormat.Spdx23 ? "documentNamespace" : "serialNumber"] =
            $"urn:uuid:{new Guid(digest.AsSpan(0, 16), bigEndian: true):D}";
        return JsonSerializer.SerializeToUtf8Bytes(document, Output);
    }

    private static string Reference(InventoryPackage package) =>
        package.Signature == "not-applicable" ? "project" : package.Purl;

    private static InventoryPackage Normalize(InventoryPackage package)
    {
        var files = package.Files.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != files.Length)
            throw new InvalidDataException("Duplicate assembly path in inventory.");

        // Preserve declarations, not license URLs or local paths. A license file is not an SPDX expression.
        var expression = package.LicenseExpression?.Trim();
        if (expression is "" or "NOASSERTION" or "NONE" ||
            expression?.Any(c => !char.IsAsciiLetterOrDigit(c) && !"-.+ ()".Contains(c)) == true)
            expression = null;
        var path = package.LicenseFile?.Replace('\\', '/');
        if (path != null && (path.Any(char.IsControl) || path.IndexOfAny([':', '?', '#', '@']) >= 0 ||
            path.Split('/').Any(s => s is "" or "." or "..")))
            path = null;
        return package with
        {
            Files = files, LicenseExpression = expression, LicenseFile = path,
            Dependencies = package.Dependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
        };
    }

    private static JsonObject CycloneDx(InventoryPackage[] packages, string timestamp, string version)
    {
        var components = new JsonArray();
        var dependencies = new JsonArray();
        foreach (var package in packages)
        {
            if (package != packages[0]) components.Add(Component(package, "library"));
            var owner = Reference(package);
            var children = new JsonArray();
            foreach (var target in package.Dependencies) children.Add(target);
            dependencies.Add(new JsonObject { ["ref"] = owner, ["dependsOn"] = children });
            foreach (var file in package.Files)
            {
                var id = $"file:{owner}#{Uri.EscapeDataString(file.Path)}";
                var component = new JsonObject
                {
                    ["type"] = "file", ["bom-ref"] = id, ["name"] = file.Name,
                    ["hashes"] = Hashes(file.Sha256),
                    ["properties"] = new JsonArray(Property("super:package", owner), Property("super:path", file.Path))
                };
                if (file.Version != null) component["version"] = file.Version;
                components.Add(component);
                children.Add(id);
                dependencies.Add(new JsonObject { ["ref"] = id, ["dependsOn"] = new JsonArray() });
            }
        }
        return new JsonObject
        {
            ["$schema"] = $"https://cyclonedx.org/schema/bom-{version}.schema.json",
            ["bomFormat"] = "CycloneDX", ["specVersion"] = version, ["version"] = 1,
            ["metadata"] = new JsonObject { ["timestamp"] = timestamp, ["component"] = Component(packages[0], "application") },
            ["components"] = components, ["dependencies"] = dependencies
        };
    }

    private static JsonObject Component(InventoryPackage package, string type)
    {
        var properties = new JsonArray(Property("super:signature", package.Signature));
        var component = new JsonObject
        {
            ["type"] = type, ["bom-ref"] = Reference(package), ["name"] = package.Name, ["properties"] = properties
        };
        if (package.Version.Length != 0) component["version"] = package.Version;
        if (package.Signature != "not-applicable") component["purl"] = package.Purl;
        if (package.Sha256 != null) component["hashes"] = Hashes(package.Sha256);
        if (package.LicenseExpression != null)
            component["licenses"] = new JsonArray(new JsonObject
            {
                ["expression"] = package.LicenseExpression, ["acknowledgement"] = "declared"
            });
        if (package.LicenseFile != null) properties.Add(Property("super:license-file", package.LicenseFile));
        return component;
    }

    private static JsonObject Property(string name, string value) => new() { ["name"] = name, ["value"] = value };

    private static JsonArray Hashes(string digest) =>
        new(new JsonObject { ["alg"] = "SHA-256", ["content"] = digest.ToLowerInvariant() });

    private static JsonObject Spdx(InventoryPackage[] inventory, string timestamp)
    {
        const string document = "SPDXRef-DOCUMENT";
        var packages = new JsonArray();
        var files = new JsonArray();
        var relationships = new JsonArray();
        var ids = inventory.Select((p, index) => (Ref: Reference(p), Id: $"SPDXRef-Package-{index}"))
            .ToDictionary(p => p.Ref, p => p.Id, StringComparer.Ordinal);
        relationships.Add(Relation(document, "DESCRIBES", ids[Reference(inventory[0])]));
        foreach (var package in inventory)
        {
            var id = ids[Reference(package)];
            packages.Add(SpdxPackage(package, id, package == inventory[0]));
            foreach (var target in package.Dependencies)
                relationships.Add(Relation(id, "DEPENDS_ON", ids[target]));
            foreach (var file in package.Files)
            {
                var fileId = $"SPDXRef-File-{files.Count}";
                var comment = $"super:assembly={file.Name}";
                if (file.Version != null) comment += $"\nsuper:version={file.Version}";
                string sha1 = file.Sha1 ?? throw new InvalidDataException("Missing SPDX file checksum.");
                files.Add(new JsonObject
                {
                    ["SPDXID"] = fileId, ["fileName"] = "./" + file.Path,
                    ["fileTypes"] = new JsonArray("BINARY"), ["comment"] = comment,
                    ["checksums"] = new JsonArray(Checksum("SHA1", sha1), Checksum("SHA256", file.Sha256)),
                    ["licenseConcluded"] = "NOASSERTION", ["copyrightText"] = "NOASSERTION"
                });
                relationships.Add(Relation(id, "CONTAINS", fileId));
            }
        }
        return new JsonObject
        {
            ["spdxVersion"] = "SPDX-2.3", ["dataLicense"] = "CC0-1.0", ["SPDXID"] = document,
            ["name"] = inventory[0].Name,
            ["creationInfo"] = new JsonObject
            {
                ["created"] = timestamp, ["creators"] = new JsonArray($"Tool: super-{typeof(SbomWriter).Assembly.GetName().Version}")
            },
            ["packages"] = packages, ["files"] = files, ["relationships"] = relationships
        };
    }

    private static JsonObject SpdxPackage(InventoryPackage package, string id, bool root)
    {
        var comment = $"super:signature={package.Signature}";
        if (package.LicenseFile != null) comment += $"\nsuper:license-file={package.LicenseFile}";
        var item = new JsonObject
        {
            ["SPDXID"] = id, ["name"] = package.Name, ["primaryPackagePurpose"] = root ? "APPLICATION" : "LIBRARY",
            ["downloadLocation"] = "NOASSERTION", ["filesAnalyzed"] = package.Files.Count != 0,
            ["licenseDeclared"] = package.LicenseExpression ?? "NOASSERTION", ["licenseConcluded"] = "NOASSERTION",
            ["copyrightText"] = "NOASSERTION", ["comment"] = comment
        };
        if (package.Version.Length != 0) item["versionInfo"] = package.Version;
        if (package.Sha256 != null) item["checksums"] = new JsonArray(Checksum("SHA256", package.Sha256));
        if (package.Files.Count != 0)
        {
            var code = package.Verification ?? throw new InvalidDataException("Missing SPDX package verification code.");
            var verification = new JsonObject { ["packageVerificationCodeValue"] = code.Value };
            if (code.ExcludedFiles.Count > 0)
                verification["packageVerificationCodeExcludedFiles"] = JsonSerializer.SerializeToNode(code.ExcludedFiles);
            item["packageVerificationCode"] = verification;
        }
        if (package.Signature != "not-applicable")
            item["externalRefs"] = new JsonArray(new JsonObject
            {
                ["referenceCategory"] = "PACKAGE-MANAGER", ["referenceType"] = "purl", ["referenceLocator"] = package.Purl
            });
        return item;
    }

    private static JsonObject Relation(string from, string type, string to) =>
        new() { ["spdxElementId"] = from, ["relationshipType"] = type, ["relatedSpdxElement"] = to };

    private static JsonObject Checksum(string algorithm, string digest) =>
        new() { ["algorithm"] = algorithm, ["checksumValue"] = digest.ToLowerInvariant() };
}
