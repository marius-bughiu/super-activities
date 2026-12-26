using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NuGet.Packaging;

namespace Super.Cli.Dependencies;

internal enum Severity { Off, Info, Low, Medium, High, Critical }

internal enum MissingData { Report, Incomplete }

internal enum SignatureMode { Configuration, Accept, Require, Off }

internal sealed record AdvisoryPolicy(bool Osv, string[] Nuget, string[] PrivateIds, Severity UnknownSeverity,
    MissingData WithoutData, int MaxSnapshotAgeDays);

internal sealed record LicensePolicy(string[] Allow, string[] Deny, Severity Denied, Severity Missing);

internal sealed record SignaturePolicy(SignatureMode Mode, Severity Invalid, Severity Untrusted);

internal sealed record VersionPolicy(Severity Prerelease, Severity Floating);

internal sealed record FeedPolicy(string[] Approved, Severity Unapproved);

internal sealed record ConfusionPolicy(string[] PublicFeeds, Severity Exists, Severity Available, string[] ReservedIds)
{
    internal bool Enabled => Exists != Severity.Off || Available != Severity.Off;
}

internal sealed record TyposquatPolicy(Severity Similar, string[] KnownIds);

// Links: One severity for all hosts that are not approved
internal sealed record AgentDocsPolicy(Severity Instructions, Severity HiddenText, Severity EncodedText, Severity Links, Severity Scripts,
    Severity Permissions, Severity AgentFiles, string[] ApprovedHosts);

// File and Sha256: Only for a finding in a file of super deps agent-docs. The hash ends the exception when the file changes.
internal sealed record AcceptedFinding(string Rule, string Package, string Reason, DateOnly? Until = null, string? File = null, string? Sha256 = null);

// default-policy.json holds every default. A policy file only names what it changes.
internal sealed partial record Policy([property: JsonPropertyName("$schema")] string? Schema, Severity FailOn, AdvisoryPolicy Advisories,
    LicensePolicy Licenses, SignaturePolicy Signatures, VersionPolicy Versions, FeedPolicy Feeds,
    ConfusionPolicy Confusion, TyposquatPolicy Typosquats, AgentDocsPolicy AgentDocs, AcceptedFinding[] Accepted)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new NameConverter<Severity>(), new NameConverter<MissingData>(), new NameConverter<SignatureMode>() }
    };

    // JsonStringEnumConverter also takes a list of names. It would read "low,high" as another severity or as off.
    private sealed class NameConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> Names =
            Enum.GetValues<T>().ToDictionary(value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString()), StringComparer.Ordinal);

        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Names.TryGetValue(reader.GetString()!, out var value) ? value : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    internal static string DefaultText { get; } = Resource("default-policy.json");

    internal static Policy Load(string? file) => Parse(file == null ? "{}" : SourceFile.Read(file).Text);

    internal static Policy Parse(string text)
    {
        try
        {
            var merged = JsonNode.Parse(DefaultText)!.AsObject();
            var changes = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false, MaxDepth = 16
            });
            Merge(merged, changes as JsonObject ?? throw new InvalidDataException("The policy must be a JSON object."));
            var policy = merged.Deserialize<Policy>(Options)!;
            policy.Validate();
            return policy;
        }
        catch (JsonException error)
        {
            // Path only contains names of settings, never a value.
            throw new InvalidDataException(error.Path is { Length: > 2 } path && path.All(c => char.IsAsciiLetterOrDigit(c) || "$.[]".Contains(c))
                ? $"The policy has an unknown or invalid setting at {path[2..]}." : "The policy is not valid. Compare it with super deps policy.");
        }
    }

    // Objects merge. A value or a list replaces the default.
    private static void Merge(JsonObject target, JsonObject changes)
    {
        foreach (var (name, value) in changes)
        {
            if (target[name] is JsonObject inner && value is JsonObject change) Merge(inner, change);
            else target[name] = value?.DeepClone();
        }
    }

    private void Validate()
    {
        if (Advisories.MaxSnapshotAgeDays is < 1 or > 3650)
            throw new InvalidDataException("advisories.maxSnapshotAgeDays must be between 1 and 3650.");
        Check("advisories.nuget", Advisories.Nuget, "the address of a feed",
            static entry => Uri.TryCreate(entry, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp));
        Check("advisories.privateIds", Advisories.PrivateIds, "a package ID, also with * and ?", IdPattern().IsMatch);
        Check("licenses.allow", Licenses.Allow, "a license");
        Check("licenses.deny", Licenses.Deny, "an identifier from the SPDX license list or one that starts with LicenseRef-", LicenseCheck.IsKnown);
        Check("feeds.approved", Feeds.Approved, "the address of a feed");
        Check("confusion.publicFeeds", Confusion.PublicFeeds, "the address of a feed");
        Check("confusion.reservedIds", Confusion.ReservedIds, "a package ID, also with * and ?", IdPattern().IsMatch);
        Check("typosquats.knownIds", Typosquats.KnownIds, "a package ID", PackageIdValidator.IsValidPackageId);
        Check("agentDocs.approvedHosts", AgentDocs.ApprovedHosts, "the name of a host, also with * at the start",
            static entry => HostPattern().IsMatch(entry));
        if (Licenses.Allow.Intersect(Licenses.Deny, StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("A license cannot be in both licenses.allow and licenses.deny.");
        // An exception that covers everything, or that nobody can explain later, is a mistake.
        if (Accepted.Any(entry => entry is null || string.IsNullOrWhiteSpace(entry.Reason) || entry.Rule.Trim('*', '?', ' ').Length == 0
                || entry.Package.Trim('*', '?', ' ').Length == 0))
            throw new InvalidDataException("Each accepted finding needs a rule, a package and a reason.");
        // Without the hash, a new version of a file could say anything. Without the file, such an entry would never match.
        if (Accepted.Any(entry => entry.File == null != (entry.Sha256 == null) || entry.File is { } file && string.IsNullOrWhiteSpace(file)
                || entry.Sha256 is { } hash && !Sha256Pattern().IsMatch(hash) || entry.Sha256 == null && entry.Rule.StartsWith("SUPER-SUP-", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("An accepted finding of super deps agent-docs needs the file and its SHA-256 hash. No other finding has them.");
    }

    // An entry that can never match looks like protection and gives none. The serializer lets null through in a list.
    private static void Check(string setting, string?[] entries, string expected, Predicate<string>? valid = null)
    {
        int wrong = Array.FindIndex(entries, entry => string.IsNullOrWhiteSpace(entry) || entry != entry.Trim() || valid?.Invoke(entry) == false);
        if (wrong >= 0) throw new InvalidDataException($"The policy has an invalid entry at {setting}[{wrong}]. It must be {expected}.");
    }

    [GeneratedRegex(@"\A[\w.*?-]+\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"\A(\*\.)?[a-z0-9-]+(\.[a-z0-9-]+)*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"\A[0-9a-fA-F]{64}\z")]
    private static partial Regex Sha256Pattern();

    // file and sha256: The file with the finding, or null for a finding about a whole package
    internal AcceptedFinding? Accepts(string rule, string package, DateOnly today, string? file = null, string? sha256 = null) => Accepted.FirstOrDefault(entry =>
        (entry.File == null ? file == null : file != null && Matches(entry.File, file) && entry.Sha256!.Equals(sha256, StringComparison.OrdinalIgnoreCase))
        && Matches(entry.Rule, rule) && Matches(entry.Package, package) && (entry.Until == null || today <= entry.Until));

    internal static bool Matches(string pattern, string text) => FileSystemName.MatchesSimpleExpression(pattern, text);

    internal static bool MatchesAny(IEnumerable<string> patterns, string text) => patterns.Any(pattern => Matches(pattern, text));

    internal static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(Policy).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
