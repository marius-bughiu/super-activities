using System.Text;
using System.Text.Json;
using Super.Cli.Sbom;
using Xunit;

namespace Super.Cli.Tests;

public sealed class SbomWriterTests
{
    private const string Expression = "MIT OR (Apache-2.0 AND BSD-3-Clause)";
    private const string SharedPath = "lib/net6.0/Shared.dll";
    private const string Timestamp = "2026-03-04T05:06:07Z";
    private static readonly AssemblyFile Shared = new(SharedPath, "Shared", "1.2.3.4", new string('b', 64), new string('a', 40));
    private static readonly AssemblyFile Native = new("runtimes/linux/native/Native.dll", "Native", null, new string('c', 64), new string('d', 40));
    private static readonly InventoryPackage Leaf = new("Z.Library", "1.0.0", new string('e', 64),
        "signed-unverified", null, @"licenses\LICENSE.txt", [Shared], [])
        { Verification = new(new string('e', 40), []) };
    private static readonly InventoryPackage Parent = new("A.Managed", "2.0.0-rc.2", new string('f', 64),
        "verified", Expression, null, [Native, Shared], [Leaf.Purl])
        { Verification = new(new string('f', 40), ["./content/doc.spdx.json"]) };
    private static readonly InventoryPackage Project = new("Robot Test", "", null, "not-applicable",
        null, null, [], [Leaf.Purl, Parent.Purl, Leaf.Purl]);
    private static readonly Inventory Sample = new(Project, [Leaf, Parent],
        new DateTimeOffset(2026, 3, 4, 6, 6, 7, TimeSpan.FromHours(1)));

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public void CycloneDxLinksEachFileToItsOwnPackageAndIncludesLeafNodes(string version)
    {
        var format = version == "1.6" ? BomFormat.CycloneDx16 : BomFormat.CycloneDx17;
        using var json = JsonDocument.Parse(SbomWriter.Write(Sample, format));
        var bom = json.RootElement;
        Assert.Equal("CycloneDX", Value(bom, "bomFormat"));
        Assert.Equal(version, Value(bom, "specVersion"));
        Assert.Equal(1, bom.GetProperty("version").GetInt32());
        Assert.StartsWith("urn:uuid:", Value(bom, "serialNumber"));
        Assert.Equal(Timestamp, Value(bom.GetProperty("metadata"), "timestamp"));
        var root = bom.GetProperty("metadata").GetProperty("component");
        Assert.Equal("application", Value(root, "type"));
        Assert.Equal(Project.Name, Value(root, "name"));
        foreach (var key in new[] { "purl", "hashes", "version", "licenses" })
            Assert.False(root.TryGetProperty(key, out _));

        var components = bom.GetProperty("components").EnumerateArray().ToDictionary(c => Value(c, "bom-ref"));
        var managed = components[Parent.Purl];
        Assert.Equal("library", Value(managed, "type"));
        Assert.Equal("pkg:nuget/A.Managed@2.0.0-rc.2", Value(managed, "purl"));
        Assert.Equal(Parent.Sha256, Value(managed.GetProperty("hashes")[0], "content"));
        Assert.Equal(Expression, Value(managed.GetProperty("licenses")[0], "expression"));
        Assert.Equal("declared", Value(managed.GetProperty("licenses")[0], "acknowledgement"));
        Assert.Equal("verified", Property(managed, "super:signature"));
        var leaf = components[Leaf.Purl];
        Assert.Equal("signed-unverified", Property(leaf, "super:signature"));
        Assert.Equal("licenses/LICENSE.txt", Property(leaf, "super:license-file"));
        Assert.False(leaf.TryGetProperty("licenses", out _));

        var graph = bom.GetProperty("dependencies").EnumerateArray().ToDictionary(d => Value(d, "ref"),
            d => d.GetProperty("dependsOn").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var rootId = Value(root, "bom-ref");
        Assert.Equal(components.Keys.Append(rootId).Order(), graph.Keys.Order());
        Assert.Equal([Parent.Purl, Leaf.Purl], graph[rootId]);
        Assert.Contains(Leaf.Purl, graph[Parent.Purl]);
        Assert.Equal(5, components.Count);
        foreach (var package in Sample.Packages)
        {
            foreach (var file in package.Files)
            {
                var id = Assert.Single(graph[package.Purl], target =>
                    Value(components[target], "type") == "file" && Property(components[target], "super:path") == file.Path);
                Assert.Empty(graph[id]);
                var component = components[id];
                Assert.Equal(package.Purl, Property(component, "super:package"));
                Assert.Equal(file.Name, Value(component, "name"));
                Assert.Equal(file.Version, component.TryGetProperty("version", out var v) ? v.GetString() : null);
                Assert.Equal("SHA-256", Value(component.GetProperty("hashes")[0], "alg"));
                Assert.Equal(file.Sha256, Value(component.GetProperty("hashes")[0], "content"));
            }
        }
    }

    [Fact]
    public void SpdxKeepsDeclaredLicensesSeparateFromConclusionsAndContainsAssemblyChecksums()
    {
        using var json = JsonDocument.Parse(SbomWriter.Write(Sample, BomFormat.Spdx23));
        var bom = json.RootElement;
        Assert.Equal("SPDX-2.3", Value(bom, "spdxVersion"));
        Assert.Equal("CC0-1.0", Value(bom, "dataLicense"));
        Assert.Equal("SPDXRef-DOCUMENT", Value(bom, "SPDXID"));
        Assert.True(Uri.IsWellFormedUriString(Value(bom, "documentNamespace"), UriKind.Absolute));
        var creation = bom.GetProperty("creationInfo");
        Assert.Equal(Timestamp, Value(creation, "created"));
        Assert.StartsWith("Tool: super-", creation.GetProperty("creators")[0].GetString());
        var packages = bom.GetProperty("packages").EnumerateArray().ToDictionary(p => Value(p, "name"));
        var root = packages[Project.Name];
        Assert.Equal("APPLICATION", Value(root, "primaryPackagePurpose"));
        Assert.False(root.GetProperty("filesAnalyzed").GetBoolean());
        Assert.False(root.TryGetProperty("packageVerificationCode", out _));
        Assert.False(packages[Leaf.Name].GetProperty("packageVerificationCode")
            .TryGetProperty("packageVerificationCodeExcludedFiles", out _));
        Assert.Equal("./content/doc.spdx.json", packages[Parent.Name].GetProperty("packageVerificationCode")
            .GetProperty("packageVerificationCodeExcludedFiles")[0].GetString());
        foreach (var key in new[] { "externalRefs", "checksums", "versionInfo" })
            Assert.False(root.TryGetProperty(key, out _));

        var files = bom.GetProperty("files").EnumerateArray().ToDictionary(f => Value(f, "SPDXID"));
        Assert.Equal(3, files.Count);
        var ids = packages.Values.Select(p => Value(p, "SPDXID")).Concat(files.Keys).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches(@"^SPDXRef-[A-Za-z0-9.-]+$", id));
        var links = bom.GetProperty("relationships").EnumerateArray().Select(r =>
            (From: Value(r, "spdxElementId"), Type: Value(r, "relationshipType"), To: Value(r, "relatedSpdxElement"))).ToArray();
        Assert.Equal(7, links.Length);
        Assert.Contains(("SPDXRef-DOCUMENT", "DESCRIBES", Value(root, "SPDXID")), links);
        Assert.Contains((Value(packages[Parent.Name], "SPDXID"), "DEPENDS_ON", Value(packages[Leaf.Name], "SPDXID")), links);
        Assert.Contains("super:license-file=licenses/LICENSE.txt", Value(packages[Leaf.Name], "comment"));
        foreach (var package in Sample.Packages)
        {
            var item = packages[package.Name];
            var id = Value(item, "SPDXID");
            Assert.Contains((Value(root, "SPDXID"), "DEPENDS_ON", id), links);
            Assert.Equal("NOASSERTION", Value(item, "downloadLocation"));
            Assert.True(item.GetProperty("filesAnalyzed").GetBoolean());
            Assert.Equal(package.Verification!.Value, Value(item.GetProperty("packageVerificationCode"), "packageVerificationCodeValue"));
            Assert.Equal(package.LicenseExpression ?? "NOASSERTION", Value(item, "licenseDeclared"));
            Assert.Equal("NOASSERTION", Value(item, "licenseConcluded"));
            Assert.Equal(package.Version, Value(item, "versionInfo"));
            Assert.Contains($"super:signature={package.Signature}", Value(item, "comment"));
            Assert.Equal(package.Sha256, Value(item.GetProperty("checksums")[0], "checksumValue"));
            var purl = item.GetProperty("externalRefs")[0];
            Assert.Equal("PACKAGE-MANAGER", Value(purl, "referenceCategory"));
            Assert.Equal("purl", Value(purl, "referenceType"));
            Assert.Equal(package.Purl, Value(purl, "referenceLocator"));
            foreach (var file in package.Files)
            {
                var link = Assert.Single(links, r => r.From == id && r.Type == "CONTAINS" &&
                    Value(files[r.To], "fileName") == "./" + file.Path);
                var entry = files[link.To];
                var hashes = entry.GetProperty("checksums").EnumerateArray().ToDictionary(
                    h => Value(h, "algorithm"), h => Value(h, "checksumValue"));
                Assert.Equal(file.Sha1, hashes["SHA1"]);
                Assert.Equal(file.Sha256, hashes["SHA256"]);
                Assert.Equal("BINARY", entry.GetProperty("fileTypes")[0].GetString());
                Assert.Equal("super:assembly=" + file.Name + (file.Version == null ? "" : "\nsuper:version=" + file.Version),
                    Value(entry, "comment"));
            }
        }
    }

    [Fact]
    public void PackageInputRetainsItsOwnPurlHashAndDllsWithoutLeakingLicenseUrls()
    {
        var root = Leaf with
        {
            Signature = "verification-failed",
            LicenseExpression = "https://private:password@feed.example/license",
            LicenseFile = "https://feed.example/license?token=private"
        };
        foreach (var format in Enum.GetValues<BomFormat>())
        {
            var bytes = SbomWriter.Write(new(root, [], Sample.Timestamp), format);
            var text = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain("private", text);
            Assert.DoesNotContain("feed.example", text);
            Assert.Contains("verification-failed", text);
            Assert.Contains(root.Purl, text);
            Assert.Contains(root.Sha256!, text);
            Assert.Contains(Shared.Sha256, text);
            Assert.Contains(SharedPath, text);
        }
    }

    [Fact]
    public void FixedTimeProducesTheSameBytesIndependentOfInputOrderAndOffset()
    {
        var reordered = new Inventory(Project with { Dependencies = [Parent.Purl, Leaf.Purl] },
            [Parent with { Files = [Shared, Native] }, Leaf], Sample.Timestamp.ToUniversalTime());
        foreach (var format in Enum.GetValues<BomFormat>())
        {
            var bytes = SbomWriter.Write(Sample, format);
            Assert.Equal(bytes, SbomWriter.Write(reordered, format));
            Assert.Equal((byte)'{', bytes[0]);
            Assert.DoesNotContain((byte)'\r', bytes);
            var key = format == BomFormat.Spdx23 ? "documentNamespace" : "serialNumber";
            using var first = JsonDocument.Parse(bytes);
            using var later = JsonDocument.Parse(SbomWriter.Write(Sample with { Timestamp = Sample.Timestamp.AddSeconds(1) }, format));
            Assert.NotEqual(Value(first.RootElement, key), Value(later.RootElement, key));
        }
    }

    [Fact]
    public void RejectsDuplicateReferencesAndDanglingEdges()
    {
        foreach (var format in Enum.GetValues<BomFormat>())
        {
            Assert.Throws<InvalidDataException>(() => SbomWriter.Write(Sample with { Packages = [Leaf, Leaf, Parent] }, format));
            Assert.Throws<InvalidDataException>(() => SbomWriter.Write(Sample with { Packages = [Parent] }, format));
            Assert.Throws<InvalidDataException>(() => SbomWriter.Write(Sample with
            {
                Packages = [Leaf with { Files = [Shared, Shared] }, Parent]
            }, format));
        }
    }

    [Fact]
    public void OnlySpdxNeedsTheSha1OfAFile()
    {
        var inventory = Sample with { Packages = [Leaf with { Files = [Shared with { Sha1 = null }] }, Parent] };
        Assert.Throws<InvalidDataException>(() => SbomWriter.Write(inventory, BomFormat.Spdx23));
        Assert.Equal(SbomWriter.Write(Sample, BomFormat.CycloneDx16), SbomWriter.Write(inventory, BomFormat.CycloneDx16));
    }

    private static string Property(JsonElement component, string name) =>
        Value(Assert.Single(component.GetProperty("properties").EnumerateArray(), p => Value(p, "name") == name), "value");

    private static string Value(JsonElement item, string key) => item.GetProperty(key).GetString()!;
}
