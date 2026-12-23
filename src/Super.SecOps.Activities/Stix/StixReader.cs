using System.Globalization;
using System.Text.Json;

namespace Super.SecOps.Activities;

/// <summary>What a bundle contains, as far as this package has types for it.</summary>
internal sealed record StixContent(Indicator[] Indicators, StixIndicator[] Patterns, StixRelationship[] Relationships, TlpLevel Tlp, string[] SkippedIds);

/// <summary>
/// Reads indicators, observables and relationships from a STIX 2.1 bundle. Unknown objects and properties are
/// ignored, because producers can add their own. Links are never opened.
/// </summary>
internal static class StixReader
{
    internal const int MaxLength = 50_000_000;

    internal static StixContent Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("The STIX bundle is empty.");
        if (text.Length > MaxLength)
            throw new ArgumentException($"The STIX bundle has {text.Length} characters. The limit is {MaxLength}.");
        JsonDocument document;
        try { document = JsonDocument.Parse(text); }
        catch (JsonException error)
        {
            // The parser's own message can quote the text.
            throw new FormatException($"The STIX bundle is not valid JSON. See line {error.LineNumber + 1}.");
        }
        using (document)
        {
            var root = document.RootElement;
            // A response of a TAXII 2.1 server has the same list without a type. An error message of the server is no empty feed.
            if (root.ValueKind != JsonValueKind.Object || !(Text(root, "type") is var type && type == "bundle" || type == "" && IsEnvelope(root)))
                throw new FormatException("The JSON text is not a STIX bundle.");
            if (!root.TryGetProperty("objects", out var objects))
                return new([], [], [], TlpLevel.None, []);
            if (objects.ValueKind != JsonValueKind.Array)
                throw new FormatException("The objects of the STIX bundle are not a list.");
            return Read(objects);
        }
    }

    private static bool IsEnvelope(JsonElement root) => !root.EnumerateObject().Any()
        || root.TryGetProperty("objects", out _) || root.TryGetProperty("more", out _) || root.TryGetProperty("next", out _);

    private static StixContent Read(JsonElement objects)
    {
        var values = new List<Indicator>();
        var patterns = new List<StixIndicator>();
        var relationships = new List<StixRelationship>();
        var skipped = new List<string>();
        // A withdrawn or harmless value must not end up in a block list, even if the bundle has it as an observable.
        var (active, withdrawn) = (new HashSet<(IndicatorType, string)>(), new HashSet<(IndicatorType, string)>());
        var strictest = TlpLevel.None;
        var markings = objects.EnumerateArray().Where(static one => Text(one, "type") == "marking-definition")
            .DistinctBy(static one => Text(one, "id")).ToDictionary(static one => Text(one, "id"), ReadMarking);
        var latest = LatestVersions(objects);
        int position = -1;
        foreach (var item in objects.EnumerateArray())
        {
            position++;
            string type = Text(item, "type"), id = Text(item, "id");
            if (latest.TryGetValue(id, out var newest) && newest.Position != position)
                continue;
            var tlp = Marking(item, markings);
            if (tlp > strictest)
                strictest = tlp;
            if (type == "indicator")
            {
                var indicator = ReadIndicator(item, id, tlp);
                patterns.Add(indicator);
                if (indicator.Value is { } value)
                {
                    values.Add(value);
                    (indicator.IsRevoked || indicator.IndicatorTypes.Contains("benign") ? withdrawn : active).Add((value.Type, value.Normalized));
                }
            }
            else if (type == "relationship" && !IsTrue(item, "revoked"))
            {
                relationships.Add(new StixRelationship
                {
                    Id = id, Type = Text(item, "relationship_type"), SourceId = Text(item, "source_ref"), TargetId = Text(item, "target_ref")
                });
            }
            else if (type != "marking-definition")
            {
                int before = values.Count;
                if (!IsTrue(item, "revoked"))
                    values.AddRange(ReadValues(item, type));
                if (values.Count == before)
                    skipped.Add(id);
            }
        }
        withdrawn.ExceptWith(active);
        return new([.. values.DistinctBy(static one => (one.Type, one.Normalized)).Where(one => !withdrawn.Contains((one.Type, one.Normalized)))], [.. patterns], [.. relationships], strictest, [.. skipped]);
    }

    /// <summary>
    /// Objects with the same identifier are versions of one object, and only the last one counts. A TAXII server
    /// can return all of them. Observables have no versions.
    /// </summary>
    private static Dictionary<string, (DateTime Modified, int Position)> LatestVersions(JsonElement objects)
    {
        var latest = new Dictionary<string, (DateTime Modified, int Position)>(StringComparer.Ordinal);
        int position = 0;
        foreach (var item in objects.EnumerateArray())
        {
            if (Time(item, "modified") is { } modified && Text(item, "id") is { Length: > 0 } id
                && !(latest.TryGetValue(id, out var other) && other.Modified > modified))
                latest[id] = (modified, position);
            position++;
        }
        return latest;
    }

    private static IEnumerable<Indicator> ReadValues(JsonElement item, string type)
    {
        IEnumerable<string> texts = type switch
        {
            "ipv4-addr" or "ipv6-addr" or "domain-name" or "url" or "email-addr" => [Text(item, "value")],
            "file" when item.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Object =>
                hashes.EnumerateObject().Where(static hash => IsKnownHash(hash.Name, hash.Value)).Select(static hash => hash.Value.GetString()!),
            "vulnerability" => ExternalIds(item, "cve").DefaultIfEmpty(Text(item, "name")),
            "attack-pattern" => ExternalIds(item, "mitre-attack"),
            _ => []
        };
        return texts.Select(static text => Classify(text)).OfType<Indicator>();
    }

    private static Indicator? Classify(string text) => IndicatorScanner.Classify(text, PublicSuffixList.Bundled);

    // A SHA3-256 hash is as long as a SHA-256 hash, so only the name tells them apart. Some producers write SHA256.
    private static bool IsKnownHash(string name, JsonElement value) => value.ValueKind == JsonValueKind.String
        && Classify(value.GetString()!) is { } hash && StixFormat.Observable(hash.Type)?.Hash is { } known
        && known.Replace("-", "").Equals(name.Replace("-", ""), StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> ExternalIds(JsonElement item, string source) =>
        Items(item, "external_references").Where(one => Text(one, "source_name") == source).Select(static one => Text(one, "external_id"));

    private static StixIndicator ReadIndicator(JsonElement item, string id, TlpLevel tlp)
    {
        string pattern = Text(item, "pattern"), type = Text(item, "pattern_type");
        return new StixIndicator
        {
            Id = id,
            Name = Text(item, "name"),
            Description = Text(item, "description"),
            Pattern = pattern,
            PatternType = type,
            IndicatorTypes = [.. Items(item, "indicator_types").Where(static one => one.ValueKind == JsonValueKind.String).Select(static one => one.GetString()!)],
            Value = type == "stix" && StixFormat.SingleValue(pattern) is { } value ? Classify(value) : null,
            ValidFrom = Time(item, "valid_from"),
            ValidUntil = Time(item, "valid_until"),
            Confidence = item.TryGetProperty("confidence", out var confidence) && confidence.ValueKind == JsonValueKind.Number
                && confidence.TryGetInt32(out int number) ? number : null,
            IsRevoked = IsTrue(item, "revoked"),
            Tlp = tlp
        };
    }

    // A granular marking restricts single properties. The outputs show them, so its label counts for the whole object.
    private static TlpLevel Marking(JsonElement item, Dictionary<string, TlpLevel> markings) =>
        Items(item, "object_marking_refs").Where(static one => one.ValueKind == JsonValueKind.String).Select(static one => one.GetString()!)
        .Concat(Items(item, "granular_markings").Select(static one => Text(one, "marking_ref"))).Select(id =>
        {
            var known = StixFormat.Tlp.Select(static tlp => (tlp.Level, tlp.Id)).Concat(StixFormat.OldTlp).FirstOrDefault(tlp => tlp.Id == id);
            return known.Id is not null ? known.Level : markings.GetValueOrDefault(id);
        }).DefaultIfEmpty(TlpLevel.None).Max();

    // A producer can define its own object for a TLP 2.0 label.
    private static TlpLevel ReadMarking(JsonElement marking) =>
        marking.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object
            && extensions.TryGetProperty(StixFormat.TlpExtension, out var extension)
            ? StixFormat.Tlp.FirstOrDefault(tlp => tlp.Label == Text(extension, "tlp_2_0")).Level : TlpLevel.None;

    private static string Text(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static bool IsTrue(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Items(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static DateTime? Time(JsonElement item, string name) => DateTime.TryParse(Text(item, name), CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time) ? time : null;
}
