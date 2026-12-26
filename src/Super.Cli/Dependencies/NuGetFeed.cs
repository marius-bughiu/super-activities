using System.Text.Json;
using NuGet.Versioning;
using Super.Cli.Sbom;

namespace Super.Cli.Dependencies;

/// <summary>Reads one NuGet V3 feed.</summary>
internal sealed class NuGetFeed(WebReader web, string address, FeedCredential? credential)
{
    private const int PageSize = 100;
    private const long MaxArchive = 1024L * 1024 * 1024;
    private Task<Dictionary<string, Uri>>? _resources;

    internal string Host => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.IdnHost : "The feed";
    internal FeedCredential? Credential => credential;

    /// <summary>The address of a resource, or null if the feed does not offer it.</summary>
    internal async Task<Uri?> ResourceAsync(string type, CancellationToken token) =>
        (await (_resources ??= IndexAsync(token))).GetValueOrDefault(type);

    private async Task<Dictionary<string, Uri>> IndexAsync(CancellationToken token)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var index)) throw NoV3();
        using var document = await web.JsonAsync(index, credential, token) ?? throw NoV3();
        try
        {
            var resources = new Dictionary<string, Uri>(StringComparer.Ordinal);
            foreach (var resource in document.RootElement.GetProperty("resources").EnumerateArray())
            {
                if (!Uri.TryCreate(resource.GetProperty("@id").GetString(), UriKind.Absolute, out var target)) continue;
                // One entry can have several types.
                var types = resource.GetProperty("@type");
                foreach (var type in types.ValueKind == JsonValueKind.Array ? types.EnumerateArray().ToArray() : [types])
                    // A feed can list several mirrors of a resource. The first one is as good as the others.
                    if (type.GetString() is { } name) resources.TryAdd(name, target);
            }
            return resources;
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { throw NoV3(); }
    }

    /// <summary>All listed and unlisted versions of an ID. Empty if the feed does not have it.</summary>
    internal async Task<IReadOnlySet<string>> VersionsAsync(string id, CancellationToken token)
    {
        using var versions = await web.JsonAsync(await ContentAsync($"{id.ToLowerInvariant()}/index.json", token), credential, token);
        try
        {
            return (versions == null ? [] : versions.RootElement.GetProperty("versions").EnumerateArray()
                .Select(version => NuGetVersion.TryParse(version.GetString(), out var number) ? number.ToNormalizedString() : throw Invalid()))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { throw Invalid(); }
    }

    /// <summary>SHA-256 of every certificate that the feed has signed packages with. Empty if it does not sign them.</summary>
    // https://learn.microsoft.com/en-us/nuget/api/repository-signatures-resource
    internal async Task<IReadOnlySet<string>> SigningCertificatesAsync(CancellationToken token)
    {
        var address = await ResourceAsync("RepositorySignatures/5.0.0", token) ?? await ResourceAsync("RepositorySignatures/4.9.0", token)
            ?? await ResourceAsync("RepositorySignatures/4.7.0", token);
        if (address == null) return new HashSet<string>();
        using var list = await web.JsonAsync(address, credential, token) ?? throw Invalid();
        try
        {
            return list.RootElement.GetProperty("signingCertificates").EnumerateArray()
                .Select(certificate => certificate.GetProperty("fingerprints").GetProperty("2.16.840.1.101.3.4.2.1").GetString() ?? "")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { throw Invalid(); }
    }

    /// <summary>Lists the newest version of each package.</summary>
    /// <returns>The packages, and whether the feed has more than these</returns>
    // limit: The most packages to list
    internal async Task<(IReadOnlyList<(string Id, string Version)> Packages, bool More)> ListAsync(CancellationToken token, int limit = 1000)
    {
        var search = await ResourceAsync("SearchQueryService/3.5.0", token) ?? await ResourceAsync("SearchQueryService/3.0.0-rc", token)
            ?? await ResourceAsync("SearchQueryService/3.0.0-beta", token) ?? await ResourceAsync("SearchQueryService", token)
            ?? throw new UnavailableException($"{Host} cannot list its packages.");
        var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // A server may give less than a full page, and it may cap the size. Only an empty page is the end.
        int seen = 0, total = 0;
        while (true)
        {
            string query = $"q=&skip={seen}&take={PageSize}&prerelease=true&semVerLevel=2.0.0";
            var page = new UriBuilder(search) { Query = search.Query.Length > 1 ? search.Query[1..] + "&" + query : query }.Uri;
            int before = packages.Count;
            try
            {
                using var result = await web.JsonAsync(page, credential, token) ?? throw Invalid();
                if (result.RootElement.TryGetProperty("totalHits", out var hits)) total = hits.GetInt32();
                foreach (var item in result.RootElement.GetProperty("data").EnumerateArray())
                {
                    seen++;
                    string id = item.GetProperty("id").GetString()!, version = item.GetProperty("version").GetString()!;
                    if (packages.Count == limit && !packages.ContainsKey(id)) return (Sorted(), true);
                    if (!Automation.PackageId(id) || !NuGetVersion.TryParse(version, out var number)) throw Invalid();
                    packages.TryAdd(id, number.ToNormalizedString());
                }
            }
            // A server can refuse to skip many results. The packages up to there still count.
            catch (UnavailableException) when (before > 0) { return (Sorted(), true); }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or ArgumentNullException or FormatException)
            {
                return before > 0 ? (Sorted(), true) : throw Invalid();
            }
            // A static feed answers every page with the same full list.
            if (packages.Count == before) return (Sorted(), packages.Count < total);
        }

        IReadOnlyList<(string, string)> Sorted() =>
            packages.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => (pair.Key, pair.Value)).ToArray();
    }

    internal async Task DownloadAsync(string id, string version, string file, CancellationToken token)
    {
        (id, version) = (id.ToLowerInvariant(), version.ToLowerInvariant());
        await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite);
        if (!await web.DownloadAsync(await ContentAsync($"{id}/{version}/{id}.{version}.nupkg", token), credential, target, MaxArchive, token))
            throw new UnavailableException($"{Host} does not have this package.");
    }

    private async Task<Uri> ContentAsync(string path, CancellationToken token)
    {
        var root = await ResourceAsync("PackageBaseAddress/3.0.0", token) ?? throw new UnavailableException($"{Host} does not offer its packages.");
        return new Uri(root.AbsoluteUri.TrimEnd('/') + "/" + path);
    }

    private UnavailableException NoV3() => new($"{Host} is not a NuGet V3 feed.");
    private UnavailableException Invalid() => new($"{Host} gave an unexpected answer.");
}
