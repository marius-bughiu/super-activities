using System.Security.Cryptography;
using System.Text.Json;

namespace Super.Cli.Dependencies;

/// <summary>Advisory data in a folder, for a computer without internet access.</summary>
internal sealed record Snapshot(DateTimeOffset Created, IReadOnlyList<IAdvisorySource> Sources)
{
    private const string Manifest = "snapshot.json";
    private const string Osv = "osv-nuget.zip";
    private const string NuGet = "nuget-advisories.json";
    private static readonly Uri OsvData = new("https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip");
    private const long MaxOsv = 512L * 1024 * 1024;
    private const int MaxNuGet = 256 * 1024 * 1024;

    private sealed record Contents(int Version, DateTimeOffset Created, string Attribution, Dictionary<string, string> Sha256);

    /// <summary>Downloads both sources. The folder must be new or empty, and it only appears when it is complete.</summary>
    internal static async Task CreateAsync(string folder, WebReader web, NuGetFeed feed, DateTimeOffset now, CancellationToken token)
    {
        if (Directory.Exists(folder) ? Directory.EnumerateFileSystemEntries(folder).Any() : File.Exists(folder))
            throw new InvalidDataException("Choose a new or empty folder for the snapshot.");
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? throw new InvalidDataException("Choose a new folder for the snapshot.");
        Directory.CreateDirectory(parent);
        string temporary = Path.Combine(parent, $".super-{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            await using (var target = new FileStream(Path.Combine(temporary, Osv), FileMode.CreateNew))
                if (!await web.DownloadAsync(OsvData, null, target, MaxOsv, token))
                    throw new UnavailableException("OSV does not publish its NuGet data at the expected address.");
            var pages = await NuGetAdvisories.DownloadAsync(web, feed, token);
            await File.WriteAllBytesAsync(Path.Combine(temporary, NuGet), JsonSerializer.SerializeToUtf8Bytes(pages), token);
            var contents = new Contents(1, now,
                "Data from OSV.dev and nuget.org. GitHub Advisory Database, CC BY 4.0, https://github.com/github/advisory-database. "
                + "OpenSSF Malicious Packages, Apache-2.0, https://github.com/ossf/malicious-packages.",
                new() { [Osv] = Digest(Path.Combine(temporary, Osv)), [NuGet] = Digest(Path.Combine(temporary, NuGet)) });
            await File.WriteAllBytesAsync(Path.Combine(temporary, Manifest),
                JsonSerializer.SerializeToUtf8Bytes(contents, JsonSerializerOptions.Web), token);
            if (Directory.Exists(folder)) Directory.Delete(folder);
            Directory.Move(temporary, folder);
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }

    internal static Snapshot Load(string folder)
    {
        try
        {
            var contents = JsonSerializer.Deserialize<Contents>(SourceFile.Read(Path.Combine(folder, Manifest)).Text, JsonSerializerOptions.Web)!;
            // The hashes find a damaged copy. They do not prove who made the snapshot.
            if (contents.Version != 1 || !new[] { Osv, NuGet }.All(name =>
                    string.Equals(contents.Sha256[name], Digest(Path.Combine(folder, name)), StringComparison.OrdinalIgnoreCase)))
                throw Invalid();
            string file = Path.Combine(folder, NuGet);
            if (new FileInfo(file).Length > MaxNuGet) throw Invalid();
            using var pages = JsonDocument.Parse(File.ReadAllBytes(file));
            IReadOnlyList<JsonElement> list = pages.RootElement.EnumerateArray().Select(page => page.Clone()).ToArray();
            return new(contents.Created, [new OsvArchive(Path.Combine(folder, Osv)), new NuGetAdvisories("nuget.org snapshot", _ => Task.FromResult(list))]);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException
            or InvalidOperationException or NullReferenceException or ArgumentException)
        {
            throw Invalid();
        }
    }

    private static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static InvalidDataException Invalid() => new("The snapshot is missing, damaged or from another version. Create it again with super deps snapshot.");
}
