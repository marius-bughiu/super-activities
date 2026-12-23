using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class ProvenanceDriftTests
{
    private const string V1 = "1.0.0.0", V2 = "2.0.0.0";
    private static readonly string A = new('a', 64), B = new('b', 64);

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    [InlineData("SPDX-2.3")]
    public void ComparesManagedAssemblyIdentitiesInsteadOfArchivePathsOrPackageHashes(string format)
    {
        var report = Report(format, ("Stable", V1, A), ("ByHash", V1, B), ("ByVersion", V2, B),
            ("Unused", V1, A), ("Another", V1, A), ("Native.dll", null, B));
        var drift = ProvenanceDrift.Compare(report,
        [
            Load("stable", V1, A.ToUpperInvariant()), Load("ByHash", V1, A), Load("ByVersion", V1, B),
            Load("Late", V2, B), Load("Late", V2, B), Load("Archive", V1, A)
        ]);
        Assert.Equal(["Archive", "Late"], drift.Added);
        Assert.Equal(["Another", "Unused"], drift.Removed);
        Assert.Equal(["ByHash", "ByVersion"], drift.Changed);
    }

    [Theory]
    [InlineData("1.6")]
    [InlineData("SPDX-2.3")]
    public void AcceptsAnyPackagedVariantButChecksEveryLoadedCopy(string format)
    {
        var report = Report(format, ("Shared", V1, A), ("Shared", V1, A), ("shared", V1, B), ("Shared", V2, B));
        var before = ProvenanceDrift.Compare(report, []);
        Assert.Equal(["Shared"], before.Removed);

        var accepted = Load("Shared", V1, B);
        var after = ProvenanceDrift.Compare(report, [accepted, Load("SHARED", V2, B)]);
        Assert.Empty(after.Added);
        Assert.Empty(after.Removed);
        Assert.Empty(after.Changed);

        // The version and hash both occur, but never together.
        var different = Load("SHARED", V2, A);
        var mixed = ProvenanceDrift.Compare(report, [different, accepted, different]);
        Assert.Equal(["Shared"], mixed.Changed);
        Assert.Empty(mixed.Added);
        Assert.Empty(mixed.Removed);
    }

    [Fact]
    public void MissingRuntimeEvidenceCannotEstablishAMatch()
    {
        var report = Report("1.6", ("UnknownVersion", V1, A), ("Unreadable", V1, A));
        var drift = ProvenanceDrift.Compare(report, [Load("Unreadable", V1, ""), Load("UnknownVersion", "", A)]);
        Assert.Equal(["UnknownVersion", "Unreadable"], drift.Changed);
    }

    [Fact]
    public void RejectsUnsupportedOrAmbiguousReportsWithoutIncludingParserDetails()
    {
        var cdx = Report("1.7", ("PrivateMarker", V1, A));
        Reject("{PrivateMarker");
        Reject("[]");
        Reject("""{"bomFormat":"CycloneDX","specVersion":"1.6"}""");
        Reject("""{"spdxVersion":"SPDX-2.2","files":[]}""");
        Reject("""{"spdxVersion":"SPDX-2.3","files":[{"fileName":"PrivateMarker"}]}""");
        Reject(cdx.Replace("1.7", "1.5"));
        Reject(cdx.Replace("CycloneDX", "unknown"));
        Reject(cdx.Insert(1, "\"spdxVersion\":\"SPDX-2.3\","));
        Reject(cdx.Insert(1, "\"components\":[],"));
        Reject(cdx.Replace("\"PrivateMarker\"", "\"PrivateMarker\",\"name\":\"Alias\""));
        Reject(cdx.Replace("PrivateMarker", "private/PrivateMarker"));
        Reject(cdx.Replace("PrivateMarker", "\\uD800"));
        Reject(Report("1.6", ("PrivateMarker", null, A)));
        Reject(Report("SPDX-2.3", ("PrivateMarker", null, A)));
        Reject(cdx.Replace(V1, "1.0-beta"));
        Reject(cdx.Replace("SHA-256", "SHA-1"));
        Reject(cdx.Replace(A, A[1..]));
        Reject(cdx.Replace(A, new string('z', 64)));
        Reject(cdx.Replace("\"hashes\":[", "\"hashes\":[{\"alg\":\"SHA-256\",\"content\":\"" + B + "\"},"));
        var spdx = Report("SPDX-2.3", ("PrivateMarker", V1, A));
        Reject(spdx.Replace("super:assembly=", "name="));
        Reject(spdx.Replace("super:version=", "version="));
        Reject(spdx.Replace("SHA256", "SHA384"));
    }

    [Fact]
    public void LimitsUtf8BytesAndNestingEvenInUnrelatedMetadata()
    {
        const int limit = 8 * 1024 * 1024;
        const string empty = """{"spdxVersion":"SPDX-2.3","files":[]}""";
        Assert.Empty(ProvenanceDrift.Compare(empty.PadRight(limit), []).Added);
        Reject(empty.PadRight(limit + 1));
        Reject(empty.Insert(1, "\"extra\":\"" + new string('é', limit / 2) + "\","));
        Reject(empty.Insert(1, "\"extra\":" + new string('[', 32) + new string(']', 32) + ","));
    }

    private static void Reject(string report)
    {
        var error = Assert.Throws<FormatException>(() => ProvenanceDrift.Compare(report, []));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("PrivateMarker", error.ToString());
    }

    private static LoadedAssembly Load(string name, string version, string digest) =>
        new(name, version, "0123456789abcdef", digest);

    // Keep the same filename for all packages to exercise collisions, including renamed managed DLLs.
    private static string Report(string format, params (string Name, string? Version, string Digest)[] files)
    {
        if (format == "SPDX-2.3")
            return JsonSerializer.Serialize(new
            {
                spdxVersion = format,
                files = files.Select(file => new
                {
                    fileName = "./lib/alias.dll",
                    comment = "super:assembly=" + file.Name + (file.Version == null ? "" : "\nsuper:version=" + file.Version),
                    checksums = new[]
                    {
                        new { algorithm = "SHA1", checksumValue = new string('0', 40) },
                        new { algorithm = "SHA256", checksumValue = file.Digest }
                    }
                })
            });

        var components = files.Select(file => (object)new
        {
            type = "file", name = file.Name, version = file.Version,
            hashes = new[] { new { alg = "SHA-256", content = file.Digest } },
            properties = new[] { new { name = "super:path", value = "lib/alias.dll" } }
        });
        return JsonSerializer.Serialize(new
        {
            bomFormat = "CycloneDX", specVersion = format,
            components = components.Prepend(new { type = "library", name = "Archive", version = V1 })
        }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
    }
}
