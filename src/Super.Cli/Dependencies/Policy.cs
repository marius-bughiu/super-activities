using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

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

internal sealed record AcceptedFinding(string Rule, string Package, string Reason, DateOnly? Until = null);

// default-policy.json holds every default. A policy file only names what it changes.
internal sealed record Policy([property: JsonPropertyName("$schema")] string? Schema, Severity FailOn, AdvisoryPolicy Advisories,
    LicensePolicy Licenses, SignaturePolicy Signatures, VersionPolicy Versions, FeedPolicy Feeds,
    ConfusionPolicy Confusion, TyposquatPolicy Typosquats, AcceptedFinding[] Accepted)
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
        if (Licenses.Allow.Intersect(Licenses.Deny, StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("A license cannot be in both licenses.allow and licenses.deny.");
        // An exception that covers everything, or that nobody can explain later, is a mistake.
        if (Accepted.Any(entry => string.IsNullOrWhiteSpace(entry.Reason) || entry.Rule.Trim('*', '?', ' ').Length == 0
                || entry.Package.Trim('*', '?', ' ').Length == 0))
            throw new InvalidDataException("Each accepted finding needs a rule, a package and a reason.");
    }

    internal AcceptedFinding? Accepts(string rule, string package, DateOnly today) => Accepted.FirstOrDefault(entry =>
        Matches(entry.Rule, rule) && Matches(entry.Package, package) && (entry.Until == null || today <= entry.Until));

    internal static bool Matches(string pattern, string text) => FileSystemName.MatchesSimpleExpression(pattern, text);

    internal static bool MatchesAny(IEnumerable<string> patterns, string text) => patterns.Any(pattern => Matches(pattern, text));

    internal static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(Policy).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
