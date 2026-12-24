using System.Text;
using System.Text.Json;

namespace Super.SecOps.Activities;

/// <summary>Writes a STIX 2.1 bundle.</summary>
internal static class StixWriter
{
    internal sealed record Options(TlpLevel Tlp, string? CreatedBy, DateTime Now, DateTime ValidFrom, DateTime? ValidUntil);

    internal static string Write(IEnumerable<Indicator> indicators, Options options)
    {
        var distinct = indicators.DistinctBy(static one => (one.Type, one.Normalized)).ToList();
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("type", "bundle");
            json.WriteString("id", NewId("bundle"));
            // A bundle without objects has no list, because the standard does not allow an empty one.
            if (distinct.Count != 0 || options.Tlp != TlpLevel.None)
                json.WriteStartArray("objects");
            if (options.Tlp != TlpLevel.None)
                WriteMarking(json, options.Tlp);
            foreach (var indicator in distinct)
            {
                if (indicator.Type == IndicatorType.Cve)
                    WriteReference(json, options, "vulnerability", "cve", indicator.Normalized, null);
                else if (indicator.Type == IndicatorType.AttackTechnique)
                    WriteReference(json, options, "attack-pattern", "mitre-attack", indicator.Normalized,
                        "https://attack.mitre.org/techniques/" + indicator.Normalized.Replace('.', '/'));
                else
                    WriteValue(json, options, indicator);
            }
            if (json.CurrentDepth == 2)
                json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    // The value, a pattern that detects it and the link between both. Standard relationships of an indicator
    // name malware or a campaign, which a list of values cannot tell.
    private static void WriteValue(Utf8JsonWriter json, Options options, Indicator indicator)
    {
        string value = StixFormat.Value(indicator);
        string? observable = StixFormat.CanBeObservable(indicator.Type, value) ? WriteObservable(json, options, indicator.Type, value) : null;

        string id = NewId("indicator");
        StartObject(json, options, "indicator", id);
        json.WriteString("name", indicator.Normalized);
        json.WriteString("pattern", StixFormat.Pattern(indicator.Type, value));
        json.WriteString("pattern_type", "stix");
        json.WriteString("pattern_version", "2.1");
        json.WriteString("valid_from", StixFormat.Time(options.ValidFrom));
        if (options.ValidUntil is { } end)
            json.WriteString("valid_until", StixFormat.Time(end));
        json.WriteEndObject();
        if (observable is null)
            return;

        StartObject(json, options, "relationship", NewId("relationship"));
        json.WriteString("relationship_type", "related-to");
        json.WriteString("source_ref", id);
        json.WriteString("target_ref", observable);
        json.WriteEndObject();
    }

    private static string WriteObservable(Utf8JsonWriter json, Options options, IndicatorType kind, string value)
    {
        var (type, _, hash) = StixFormat.Observable(kind)!.Value;
        string observable = StixFormat.ObservableId(kind, value);
        json.WriteStartObject();
        json.WriteString("type", type);
        json.WriteString("spec_version", "2.1");
        json.WriteString("id", observable);
        WriteMarkingReference(json, options);
        if (hash is null)
        {
            json.WriteString("value", value);
        }
        else
        {
            json.WriteStartObject("hashes");
            json.WriteString(hash, value);
            json.WriteEndObject();
        }
        json.WriteEndObject();
        return observable;
    }

    private static void WriteReference(Utf8JsonWriter json, Options options, string type, string source, string id, string? url)
    {
        StartObject(json, options, type, NewId(type));
        json.WriteString("name", id);
        json.WriteStartArray("external_references");
        json.WriteStartObject();
        json.WriteString("source_name", source);
        json.WriteString("external_id", id);
        if (url is not null)
            json.WriteString("url", url);
        json.WriteEndObject();
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void StartObject(Utf8JsonWriter json, Options options, string type, string id)
    {
        json.WriteStartObject();
        json.WriteString("type", type);
        json.WriteString("spec_version", "2.1");
        json.WriteString("id", id);
        if (options.CreatedBy is not null)
            json.WriteString("created_by_ref", options.CreatedBy);
        json.WriteString("created", StixFormat.Time(options.Now));
        json.WriteString("modified", StixFormat.Time(options.Now));
        WriteMarkingReference(json, options);
    }

    private static void WriteMarkingReference(Utf8JsonWriter json, Options options)
    {
        if (options.Tlp == TlpLevel.None)
            return;
        json.WriteStartArray("object_marking_refs");
        json.WriteStringValue(StixFormat.Tlp.First(one => one.Level == options.Tlp).Id);
        json.WriteEndArray();
    }

    private static void WriteMarking(Utf8JsonWriter json, TlpLevel level)
    {
        var (_, label, id) = StixFormat.Tlp.First(one => one.Level == level);
        json.WriteStartObject();
        json.WriteString("type", "marking-definition");
        json.WriteString("spec_version", "2.1");
        json.WriteString("id", id);
        json.WriteString("created", StixFormat.TlpCreated);
        json.WriteString("name", "TLP:" + label.ToUpperInvariant());
        json.WriteStartObject("extensions");
        json.WriteStartObject(StixFormat.TlpExtension);
        json.WriteString("extension_type", "property-extension");
        json.WriteString("tlp_2_0", label);
        json.WriteEndObject();
        json.WriteEndObject();
        json.WriteEndObject();
    }

    // Section 2.9 asks for random identifiers here. Only observables have computed ones.
    private static string NewId(string type) => $"{type}--{Guid.NewGuid():D}";
}
