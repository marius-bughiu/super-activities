using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace Super.Cli.Dependencies;

internal sealed record Advisory(string Id, IReadOnlyList<string> Aliases, Severity? Severity, string? Summary, string Source)
{
    /// <summary>The source names the advisory, but did not give its details.</summary>
    internal bool Unread { get; init; }
}

// HasData: The source knows at least one advisory for this ID, for any version.
// Withheld: The source was not asked, so that it does not learn the ID.
internal sealed record PackageAdvisories(bool HasData, IReadOnlyList<Advisory> Found, bool Withheld = false);

internal interface IAdvisorySource
{
    string Name { get; }

    /// <summary>Answers in the order of the packages.</summary>
    /// <exception cref="UnavailableException">The source cannot answer. No package counts as checked.</exception>
    Task<IReadOnlyList<PackageAdvisories>> FindAsync(IReadOnlyList<AuditPackage> packages, CancellationToken token);
}

internal static partial class AdvisoryId
{
    // An ID ends up in a report, a link and a file name of the terminal's history. Accept known characters only.
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]{1,15}-[A-Za-z0-9-]{1,60}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    internal static bool IsValid(string? id) => id != null && Pattern().IsMatch(id);

    internal static string Link(string id) => id.StartsWith("GHSA-", StringComparison.Ordinal)
        ? "https://github.com/advisories/" + id : "https://osv.dev/vulnerability/" + id;
}

/// <summary>GitHub advisories in the format that NuGet Audit uses. The whole list is read, so the feed learns no package ID.</summary>
internal sealed class NuGetAdvisories(string name, Func<CancellationToken, Task<IReadOnlyList<JsonElement>>> pages) : IAdvisorySource
{
    private const string Resource = "VulnerabilityInfo/6.7.0";
    private const int MaxPages = 16;

    public string Name => name;

    internal static async Task<IReadOnlyList<JsonElement>> DownloadAsync(WebReader web, NuGetFeed feed, CancellationToken token)
    {
        var index = await feed.ResourceAsync(Resource, token)
            ?? throw new UnavailableException($"{feed.Host} publishes no vulnerability data.");
        using var list = await web.JsonAsync(index, feed.Credential, token) ?? throw Invalid(feed.Host);
        try
        {
            if (list.RootElement.GetArrayLength() is 0 or > MaxPages) throw Invalid(feed.Host);
            var pages = new List<JsonElement>();
            foreach (var item in list.RootElement.EnumerateArray())
            {
                using var page = await web.JsonAsync(new Uri(item.GetProperty("@id").GetString()!, UriKind.Absolute), feed.Credential, token)
                    ?? throw Invalid(feed.Host);
                pages.Add(page.RootElement.Clone());
            }
            return pages;
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or UriFormatException or ArgumentNullException)
        {
            throw Invalid(feed.Host);
        }
    }

    public async Task<IReadOnlyList<PackageAdvisories>> FindAsync(IReadOnlyList<AuditPackage> packages, CancellationToken token)
    {
        var data = await pages(token);
        try { return packages.Select(package => Find(data, package)).ToArray(); }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
        {
            throw Invalid(Name);
        }
    }

    private static PackageAdvisories Find(IReadOnlyList<JsonElement> pages, AuditPackage package)
    {
        var entries = new List<JsonElement>();
        // A page without entries can be an empty array. Every other shape throws, because data that nobody can read
        // does not mean that there is no advisory.
        foreach (var page in pages.Where(page => page.ValueKind != JsonValueKind.Array || page.GetArrayLength() > 0))
            if (page.TryGetProperty(package.Id.ToLowerInvariant(), out var list)) entries.AddRange(list.EnumerateArray());
        return new(entries.Count > 0, entries
            .Where(entry => VersionRange.Parse(entry.GetProperty("versions").GetString()!).Satisfies(package.Number))
            .Select(entry => new Advisory(Id(entry.GetProperty("url").GetString()), [], entry.GetProperty("severity").GetInt32() switch
            {
                0 => Severity.Low, 1 => Severity.Medium, 2 => Severity.High, 3 => Severity.Critical, _ => null
            }, null, "nuget.org")).ToArray());
    }

    private static string Id(string? link)
    {
        string? id = link?.TrimEnd('/').Split('/')[^1];
        return AdvisoryId.IsValid(id) ? id! : throw new FormatException();
    }

    private static UnavailableException Invalid(string host) => new($"The vulnerability data of {host} is not valid.");
}

/// <summary>Asks api.osv.dev for each ID and version.</summary>
internal sealed class OsvApi(WebReader web, IReadOnlyList<string> privateIds) : IAdvisorySource
{
    private static readonly Uri Batch = new("https://api.osv.dev/v1/querybatch");
    // The API answers "too many queries" above 1000. Each package needs two.
    private const int BatchSize = 500;
    private const int MaxPages = 20;

    public string Name => "OSV";

    public async Task<IReadOnlyList<PackageAdvisories>> FindAsync(IReadOnlyList<AuditPackage> packages, CancellationToken token)
    {
        var found = new Dictionary<AuditPackage, (bool HasData, HashSet<string> Ids)>(ReferenceEqualityComparer.Instance);
        foreach (var chunk in packages.Where(package => !package.IsProcess && !Policy.MatchesAny(privateIds, package.Id)).Chunk(BatchSize))
        {
            // The query without a version tells an ID without advisories from an ID that OSV does not know.
            var queries = chunk.SelectMany(package => new Query[] { new(package, true, null), new(package, false, null) }).ToArray();
            foreach (var package in chunk) found[package] = (false, []);
            for (int page = 0; queries.Length > 0; page++)
            {
                if (page == MaxPages) throw Invalid();
                queries = await AskAsync(queries, found, token);
            }
        }

        // The batch only returns IDs. Severity and summary are in the record of each advisory.
        var records = new Dictionary<string, Advisory?>(StringComparer.Ordinal);
        foreach (var ids in found.Values.SelectMany(entry => entry.Ids).Distinct().Chunk(8))
            foreach (var (id, record) in await Task.WhenAll(ids.Select(async id => (id, await RecordAsync(id, token)))))
                records[id] = record;
        return packages.Select(package => found.TryGetValue(package, out var entry)
            ? new PackageAdvisories(entry.HasData, entry.Ids.Select(id => records[id]).OfType<Advisory>().ToArray())
            : new PackageAdvisories(false, [], Withheld: true)).ToArray();
    }

    private sealed record Query(AuditPackage Package, bool Versioned, string? Page);

    private async Task<Query[]> AskAsync(Query[] queries, Dictionary<AuditPackage, (bool HasData, HashSet<string> Ids)> found, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            queries = queries.Select(query => new
            {
                package = new { name = query.Package.Id, ecosystem = "NuGet" },
                version = query.Versioned ? query.Package.Version : null,
                page_token = query.Page
            })
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        using var answer = await web.JsonAsync(Batch, null, token, body) ?? throw Invalid();
        try
        {
            var results = answer.RootElement.GetProperty("results");
            if (results.GetArrayLength() != queries.Length) throw Invalid();
            var next = new List<Query>();
            foreach (var (query, result) in queries.Zip(results.EnumerateArray()))
            {
                if (result.TryGetProperty("vulns", out var advisories))
                    foreach (var advisory in advisories.EnumerateArray())
                    {
                        string? id = advisory.GetProperty("id").GetString();
                        if (!AdvisoryId.IsValid(id)) throw Invalid();
                        found[query.Package] = (true, found[query.Package].Ids);
                        if (query.Versioned) found[query.Package].Ids.Add(id!);
                    }
                // One known advisory is enough for the query without a version.
                if (result.TryGetProperty("next_page_token", out var page) && page.GetString() is { Length: > 0 } text
                    && (query.Versioned || !found[query.Package].HasData))
                    next.Add(query with { Page = text });
            }
            return next.ToArray();
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { throw Invalid(); }
    }

    // Null means withdrawn. An advisory without a readable record is still an advisory.
    private async Task<Advisory?> RecordAsync(string id, CancellationToken token)
    {
        try
        {
            using var record = await web.JsonAsync(new Uri("https://api.osv.dev/v1/vulns/" + id), null, token);
            if (record != null)
            {
                // Reading checks the ID, so the record of another advisory withdraws nothing.
                var advisory = OsvRecord.Read(record.RootElement, id);
                return OsvRecord.IsWithdrawn(record.RootElement) ? null : advisory;
            }
        }
        catch (Exception error) when (error is UnavailableException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        return new(id, [], OsvRecord.Known(id), null, "OSV") { Unread = true };
    }

    private static UnavailableException Invalid() => new("api.osv.dev gave an unexpected answer.");
}

/// <summary>Finds advisories in the archive of all NuGet records that OSV publishes.</summary>
internal sealed class OsvArchive(string file) : IAdvisorySource
{
    private const int MaxRecord = 8 * 1024 * 1024;
    private const long MaxTotal = 2L * 1024 * 1024 * 1024;

    public string Name => "OSV snapshot";

    public async Task<IReadOnlyList<PackageAdvisories>> FindAsync(IReadOnlyList<AuditPackage> packages, CancellationToken token)
    {
        var byId = packages.ToLookup(package => package.Id, StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = packages.ToDictionary(package => package, _ => new List<Advisory>(), (IEqualityComparer<AuditPackage>)ReferenceEqualityComparer.Instance);
        try
        {
            using var archive = ZipFile.OpenRead(file);
            long total = 0;
            foreach (var entry in archive.Entries.Where(entry => entry.FullName.EndsWith(".json", StringComparison.Ordinal)))
            {
                token.ThrowIfCancellationRequested();
                if (entry.Length > MaxRecord || (total += entry.Length) > MaxTotal) throw Invalid();
                await using var stream = entry.Open();
                using var record = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                var root = record.RootElement;
                foreach (var affected in OsvRecord.Affected(root, byId.Contains))
                    foreach (var package in byId[affected.Id])
                    {
                        known.Add(package.Id);
                        if (affected.Includes(package.Number) && found[package].All(advisory => advisory.Id != root.GetProperty("id").GetString()))
                            found[package].Add(OsvRecord.Read(root));
                    }
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw Invalid();
        }
        return packages.Select(package => new PackageAdvisories(known.Contains(package.Id), found[package])).ToArray();
    }

    private static UnavailableException Invalid() => new("The OSV data of the snapshot cannot be read.");
}

// The parts of the OSV format that the audit needs. See https://ossf.github.io/osv-schema/
internal static partial class OsvRecord
{
    internal sealed record AffectedPackage(string Id, IReadOnlySet<string> Versions, IReadOnlyList<Range> Ranges)
    {
        internal bool Includes(NuGetVersion version) =>
            Versions.Contains(version.ToNormalizedString()) || Ranges.Any(range => range.Includes(version));
    }

    /// <summary>Changes in the order of their versions. Without a version, a change comes before all of them, and a limit after.</summary>
    internal sealed record Range(IReadOnlyList<(string Kind, NuGetVersion? Version)> Changes)
    {
        // The evaluation of the OSV schema.
        internal bool Includes(NuGetVersion version)
        {
            var limits = Changes.Where(change => change.Kind == "limit").ToArray();
            if (limits.Length > 0 && limits.All(limit => limit.Version != null && version >= limit.Version)) return false;
            bool affected = false;
            foreach (var (kind, at) in Changes)
                affected = kind switch
                {
                    "introduced" => affected || at == null || version >= at,
                    "fixed" => affected && version < at!,
                    "last_affected" => affected && version <= at!,
                    _ => affected
                };
            return affected;
        }
    }

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex Timestamp();

    /// <summary>Whether the advisory no longer counts.</summary>
    /// <exception cref="FormatException">The field holds no time, so nobody knows.</exception>
    internal static bool IsWithdrawn(JsonElement record)
    {
        if (!record.TryGetProperty("withdrawn", out var field) || field.ValueKind == JsonValueKind.Null) return false;
        return field.ValueKind == JsonValueKind.String && field.GetString() is { } text && Timestamp().IsMatch(text)
            && DateTime.TryParseExact(text[..19], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? true : throw new FormatException();
    }

    // Records from the OpenSSF list of malicious packages have no severity.
    internal static Severity? Known(string id) => id.StartsWith("MAL-", StringComparison.Ordinal) ? Severity.Critical : null;

    internal static Advisory Read(JsonElement record, string? expected = null)
    {
        string? id = record.GetProperty("id").GetString();
        if (!AdvisoryId.IsValid(id) || expected != null && id != expected) throw new InvalidOperationException();
        // OSV also lists the IDs of other ecosystems. A reader searches for these.
        var aliases = Items(record, "aliases", orNull: true).Select(alias => alias.GetString())
            .Where(alias => AdvisoryId.IsValid(alias) && alias!.Split('-')[0] is "CVE" or "GHSA" or "MAL").Take(10).ToArray();
        Severity? severity = Known(id!)
            ?? Text(record, "database_specific", "severity")?.ToUpperInvariant() switch
            {
                "LOW" => Severity.Low, "MODERATE" or "MEDIUM" => Severity.Medium, "HIGH" => Severity.High, "CRITICAL" => Severity.Critical, _ => (Severity?)null
            };
        string? summary = record.TryGetProperty("summary", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        return new(id!, aliases!, severity, string.IsNullOrWhiteSpace(summary) ? null : summary, "OSV");
    }

    /// <summary>What a record says about the wanted packages. A withdrawn one says nothing.</summary>
    internal static IEnumerable<AffectedPackage> Affected(JsonElement record, Func<string, bool> wanted)
    {
        foreach (var affected in Items(record, "affected", orNull: true))
        {
            // An entry without a package is about source code.
            if (!affected.TryGetProperty("package", out var package) || Required(package, "ecosystem") != "NuGet") continue;
            string name = Required(package, "name");
            if (!wanted(name)) continue;
            // Only here, because a damaged record about another package does not matter.
            if (IsWithdrawn(record)) yield break;
            var versions = Items(affected, "versions").Select(version => Parse(version.GetString()).ToNormalizedString())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            yield return new(name, versions, Items(affected, "ranges").Where(NamesVersions).Select(range => new Range(Changes(range))).ToArray());
        }
    }

    private static bool NamesVersions(JsonElement range) => Required(range, "type") switch
    {
        "ECOSYSTEM" or "SEMVER" => true,
        // Commits say nothing about a version.
        "GIT" => false,
        _ => throw new FormatException()
    };

    private static (string Kind, NuGetVersion? Version)[] Changes(JsonElement range)
    {
        var events = Items(range, "events").Select(change => change.EnumerateObject().Select(Change).ToArray()).ToArray();
        // Every range starts somewhere. A damaged one without a start would affect no version at all.
        if (events.Any(changes => changes.Length == 0) || !events.Any(changes => changes.Any(change => change.Kind == "introduced"))) throw new FormatException();
        return events.SelectMany(changes => changes).OrderBy(change => change.Version).ToArray();
    }

    private static (string Kind, NuGetVersion? Version) Change(JsonProperty change)
    {
        string? value = change.Value.GetString();
        // Without the meaning of a change, no version has a reliable answer.
        if (change.Name is not ("introduced" or "limit" or "fixed" or "last_affected")) throw new FormatException();
        return (change.Name, (change.Name, value) is ("introduced", "0") or ("limit", "*") ? null : Parse(value));
    }

    private static NuGetVersion Parse(string? version) => NuGetVersion.TryParse(version, out var number) ? number : throw new FormatException();

    // Throws if the value is no list. The schema allows null for the lists of a record, but not for those that name versions.
    private static IEnumerable<JsonElement> Items(JsonElement parent, string name, bool orNull = false) =>
        parent.TryGetProperty(name, out var list) && !(orNull && list.ValueKind == JsonValueKind.Null) ? list.EnumerateArray() : [];

    private static string Required(JsonElement parent, string name) => parent.GetProperty(name).GetString() ?? throw new FormatException();

    private static string? Text(JsonElement parent, string first, string second) =>
        parent.TryGetProperty(first, out var inner) && inner.ValueKind == JsonValueKind.Object
        && inner.TryGetProperty(second, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
