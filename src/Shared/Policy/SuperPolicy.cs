using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Shared;

/// <summary>What a log, a status or an event says about the policy of a run.</summary>
internal sealed record PolicyStamp(string Id, long Version, string Sha256);

/// <param name="Name">The setting or member.</param>
/// <param name="Text">What is wrong with it, without its value.</param>
/// <param name="Gap">Whether a run ignores this part of the policy. Other problems are contradictions for the author.</param>
internal sealed record PolicyProblem(string Name, string Text, bool Gap = true);

/// <summary>The payload of a signed policy, format version 1. docs/super-policy.schema.json describes it.</summary>
internal sealed class SuperPolicy
{
    internal const int SchemaVersion = 1;
    private const long MaxVersion = (1L << 53) - 1;
    private readonly Dictionary<string, JsonElement> _settings = new(StringComparer.Ordinal);

    internal PolicyStamp Stamp { get; }
    internal DateTimeOffset? NotAfter { get; }
    /// <summary>Everything that a reader of this version cannot apply or that contradicts itself.</summary>
    internal IReadOnlyList<PolicyProblem> Problems { get; }
    internal IReadOnlyCollection<string> Keys => _settings.Keys;

    private SuperPolicy(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
        var problems = new List<PolicyProblem>();
        var members = Members(document.RootElement, "The policy");
        if (!members.TryGetValue("schemaVersion", out var format) || format.ValueKind != JsonValueKind.Number ||
            !format.TryGetInt32(out int number) || number != SchemaVersion)
            throw Invalid($"schemaVersion must be {SchemaVersion}.");
        if (Text(members, "id") is not { } id || !ValidId(id))
            throw Invalid("id needs a letter followed by up to 62 letters, digits, periods, underscores or hyphens.");
        if (!members.TryGetValue("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt64(out long current) || current is < 1 or > MaxVersion)
            throw Invalid("version must be a whole number from 1. Increase it with every change.");
        if (members.ContainsKey("notAfter"))
            NotAfter = Text(members, "notAfter") is { } end && Regex.IsMatch(end, @"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?Z\z") &&
                DateTimeOffset.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                    ? time : throw Invalid("notAfter must be a UTC time such as 2027-06-30T23:59:59Z.");
        // The payload is the exact file that the author signed, so anyone can compute this again.
        Stamp = new(id, current, SignedDocument.Hash(payload));
        foreach (var name in members.Keys)
            if (name is not ("$schema" or "schemaVersion" or "id" or "version" or "notAfter" or "description" or "settings"))
                problems.Add(new(name, "The policy format has no such member."));

        if (!members.TryGetValue("settings", out var settings)) throw Invalid("settings is missing.");
        foreach (var (key, value) in Members(settings, "settings"))
        {
            var known = PolicySetting.Find(key);
            var problem = known == null ? "This version of Super has no such policy setting." : known.Check(value);
            if (problem == null) _settings.Add(key, value.Clone());
            else problems.Add(new(key, problem));
        }
        var forbidden = List(PolicySetting.ForbiddenTypes);
        foreach (var setting in PolicySetting.All)
        {
            var types = Needs(setting);
            if (types.Overlaps(forbidden))
                problems.Add(new(setting.Key, "The policy also forbids an extension that this needs.", Gap: false));
            if (_settings.ContainsKey(PolicySetting.AllowedTypes) && !types.IsSubsetOf(List(PolicySetting.AllowedTypes)))
                problems.Add(new(setting.Key, "The policy does not allow every extension that this needs.", Gap: false));
        }
        Problems = problems;
    }

    internal static SuperPolicy Parse(byte[] payload)
    {
        try { return new(payload); }
        catch (JsonException) { throw Invalid("The policy is not plain JSON in UTF-8 without comments and byte order mark."); }
        // An unpaired surrogate or an invalid byte in a text.
        catch (InvalidOperationException) { throw Invalid("The policy contains a text that is not valid UTF-8."); }
    }

    internal static bool ValidId(string text) => Regex.IsMatch(text, @"\A[A-Za-z][A-Za-z0-9._-]{0,62}\z");

    internal bool Expired(DateTimeOffset now) => now > NotAfter;

    /// <summary>The value of a setting in the policy, or null if the policy says nothing about it.</summary>
    internal JsonElement? Find(string key) => _settings.TryGetValue(key, out var value) ? value : null;

    /// <summary>Combine a setting with the value from the other sources.</summary>
    internal PolicyResult Apply(string key, string? current) =>
        _settings.TryGetValue(key, out var rule) ? PolicySetting.Find(key)!.Apply(rule, current) : new(current, false);

    /// <summary>A list that only the policy sets.</summary>
    internal HashSet<string> List(string key) => _settings.TryGetValue(key, out var value)
        ? PolicySetting.Entries(value).ToHashSet(StringComparer.Ordinal) : new(StringComparer.Ordinal);

    /// <summary>The extension types that must run: those that the policy names and those of the switches that it turns on.</summary>
    internal HashSet<string> Required() => PolicySetting.All.SelectMany(Needs).ToHashSet(StringComparer.Ordinal);

    private HashSet<string> Needs(PolicySetting setting) => setting.Key == PolicySetting.RequiredTypes ? List(setting.Key)
        : setting.Extension is { } type && _settings.ContainsKey(setting.Key) ? new(StringComparer.Ordinal) { type } : new(StringComparer.Ordinal);

    // Readers disagree about which of two members counts, so a second one makes the document invalid.
    private static Dictionary<string, JsonElement> Members(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid($"{name} must be a JSON object.");
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateObject())
            if (!result.TryAdd(item.Name, item.Value)) throw Invalid("The policy names a member twice.");
        return result;
    }

    private static string? Text(Dictionary<string, JsonElement> members, string name) =>
        members.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PolicyException Invalid(string detail) => new("invalid_policy", detail);
}
