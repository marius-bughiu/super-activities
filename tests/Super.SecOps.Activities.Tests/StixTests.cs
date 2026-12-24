using System.Text.Json;
using System.Text.Json.Nodes;
using Corvus.Text.Json.RuntimeEvaluator;
using Xunit;
using JsonSchemaResultsCollector = Corvus.Text.Json.JsonSchemaResultsCollector;
using JsonSchemaResultsLevel = Corvus.Text.Json.JsonSchemaResultsLevel;

namespace Super.SecOps.Activities.Tests;

public sealed class StixTests
{
    private const string Producer = "identity--c3f2a1b0-5d5e-4e0f-9f34-6d0f5f2b7a11";
    // Validate JSON Schema ignores formats such as email, so these tests use its engine with other options.
    private static readonly Lazy<JsonSchemaEvaluator> Schema = new(static () => JsonSchemaEvaluator.Compile(LoadSchema(), new()
    {
        DefaultDialect = JsonSchemaDialect.Draft202012, CodeGeneration = JsonSchemaCodeGeneration.Disabled, AssertFormat = true, MaxDepth = 64
    }));

    private static List<string> Errors(string bundle)
    {
        using var results = JsonSchemaResultsCollector.Create(JsonSchemaResultsLevel.Detailed);
        var errors = new List<string>();
        if (!Schema.Value.Evaluate(bundle, results))
            foreach (var one in results.EnumerateResults())
                if (!one.IsMatch)
                    errors.Add($"{one.GetDocumentEvaluationLocationText()}: {one.GetMessageText()}");
        return errors;
    }

    private static string Build(object indicators, TlpLevel tlp = TlpLevel.None, Action<BuildStixBundle>? configure = null)
    {
        var activity = new BuildStixBundle { Indicators = new(_ => indicators), Tlp = tlp };
        configure?.Invoke(activity);
        return (string)Make.Run(activity)["Bundle"];
    }

    private static IDictionary<string, object> Parse(string bundle) => Make.Run(new ParseStixBundle { Bundle = bundle });

    [Theory]
    [InlineData(TlpLevel.None)]
    [InlineData(TlpLevel.Clear)]
    [InlineData(TlpLevel.Green)]
    [InlineData(TlpLevel.Amber)]
    [InlineData(TlpLevel.AmberStrict)]
    [InlineData(TlpLevel.Red)]
    public void BundlesFollowTheOasisSchemas(TlpLevel tlp)
    {
        var indicators = Make.EveryType.Select(one => one.Value).Append("http://example.com/it's\\here?a=\"b\"").ToArray();
        string bundle = Build(indicators, tlp, one =>
        {
            one.CreatedBy = Producer;
            one.ValidFrom = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            one.ValidUntil = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        });
        Assert.Empty(Errors(bundle));
        Assert.Empty(Errors(Build(indicators, tlp)));
        Assert.Empty(Errors(Build(Array.Empty<string>(), tlp)));

        var outputs = Parse(bundle);
        Assert.Equal(tlp, outputs["Tlp"]);
        Assert.Equal(indicators.Select(one => Make.Indicator(one).Normalized).Distinct().Order(), ((Indicator[])outputs["Indicators"]).Select(one => one.Normalized).Order());
        Assert.All((StixIndicator[])outputs["Patterns"], one =>
        {
            Assert.Equal(("stix", tlp, new DateTime(2027, 1, 1), DateTimeKind.Utc), (one.PatternType, one.Tlp, one.ValidUntil, one.ValidUntil!.Value.Kind));
            Assert.Equal(one.Name, one.Value?.Normalized);
        });
        Assert.All((StixRelationship[])outputs["Relationships"], one => Assert.Equal("related-to", one.Type));
        Assert.Empty((string[])outputs["SkippedIds"]);
    }

    /// <summary>STIX needs an end after the start, and the bundle has milliseconds.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(9_999, false)]
    [InlineData(10_000, true)]
    public void TheEndIsLaterInTheBundleToo(int ticks, bool allowed)
    {
        var start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        string Run() => Build("example.com", configure: one => (one.ValidFrom, one.ValidUntil) = (start, start.AddTicks(ticks)));
        if (!allowed)
        {
            Assert.Contains("milliseconds", Assert.Throws<ArgumentException>(Run).Message);
            return;
        }
        string bundle = Run();
        Assert.Contains("\"valid_from\": \"2026-12-01T00:00:00.000Z\"", bundle);
        Assert.Contains("\"valid_until\": \"2026-12-01T00:00:00.001Z\"", bundle);
    }

    /// <summary>The schemas must be able to fail, or the test above proves nothing.</summary>
    [Theory]
    [InlineData("\"spec_version\": \"2.1\"", "\"spec_version\": \"9.9\"")]
    [InlineData("\"pattern_type\": \"stix\",", "")]
    [InlineData("indicator--", "indicators--")]
    [InlineData("\"objects\": [", "\"objects\": [ 5,")]
    [InlineData("\"type\": \"bundle\"", "\"type\": \"box\"")]
    // These are formats.
    [InlineData("\"value\": \"example.com\"", "\"value\": \"foo_bar.example.com\"")]
    [InlineData("\"value\": \"example.com\"", "\"value\": \"xn--ls8h.la\"")]
    [InlineData("\"value\": \"ana@example.com\"", "\"value\": \"m\u00fcller@example.com\"")]
    [InlineData("\"value\": \"ana@example.com\"", "\"value\": \"ana@foo_bar.example.com\"")]
    [InlineData("\"value\": \"http://example.com/a\"", "\"value\": \"http://example.com/a|b\"")]
    public void TheSchemasNoticeMistakes(string text, string wrong)
    {
        string bundle = Build(new[] { "example.com", "ana@example.com", "http://example.com/a" });
        Assert.Empty(Errors(bundle));
        Assert.Contains(text, bundle);
        Assert.NotEmpty(Errors(bundle.Replace(text, wrong)));
    }

    /// <summary>
    /// The standard wants names of RFC 5890 and plain email addresses in an observable. Other values are real too. They
    /// keep their pattern, and the rest of the bundle stays usable.
    /// </summary>
    [Theory]
    [InlineData("a--b.example.com", true)]
    [InlineData("m\u00fcnchen.de", true)]
    [InlineData("fa\u00df.de", true)]
    [InlineData("\u043d\u0435\u0442.\u0440\u0444", true)]
    [InlineData("\u0627\u0628.com", true)]
    [InlineData("ana@m\u00fcnchen.de", true)]
    [InlineData("o'neill+x/y=z@example.com", true)]
    [InlineData("http://foo_bar.example.com/a|b?c=[\u00fc]#d#e", true)] // A URL has other rules.
    [InlineData("foo_bar.example.com", false)]
    [InlineData("_dmarc.example.com", false)]
    [InlineData("ab--c.example.com", false)]
    [InlineData("xn--a.example.com", false)]
    [InlineData("xn--ls8h.la", false)] // An emoji.
    [InlineData("1\u0627.com", false)] // Both writing directions.
    [InlineData("ana@foo_bar.example.com", false)]
    [InlineData("m\u00fcller@example.com", false)]
    public void AnObservableHasOnlyValuesOfTheStandard(string text, bool allowed)
    {
        string bundle = Build(new[] { text, "203.0.113.5" }, TlpLevel.Green, one => one.CreatedBy = Producer);
        Assert.Empty(Errors(bundle));
        string value = Make.Indicator(text).Normalized;
        var objects = JsonNode.Parse(bundle)!["objects"]!.AsArray();
        Assert.Equal(allowed, objects.Any(one => (string?)one!["value"] == value));
        Assert.Equal(allowed ? 2 : 1, objects.Count(static one => (string?)one!["type"] == "relationship"));
        var outputs = Parse(bundle);
        Assert.Equal([value, "203.0.113.5"], ((Indicator[])outputs["Indicators"]).Select(static one => one.Normalized));
        Assert.Equal([value, "203.0.113.5"], ((StixIndicator[])outputs["Patterns"]).Select(static one => one.Value?.Normalized));
    }

    // The engine refuses the first two names by mistake.
    [Theory]
    [InlineData("a.1.example.com", true)]
    [InlineData("1.2.example", true)]
    [InlineData("a", true)]
    [InlineData("xn--mnchen-3ya", true)]
    [InlineData("xn--abc", false)]
    [InlineData("xn--.com", false)]
    [InlineData("a.xn--l-0ga5h.b", false)]
    [InlineData("xn--ral-bnd.com", false)] // A mark that encloses the letter.
    [InlineData("xn--e8j5gf.com", false)] // A repeat sign.
    public void NamesFollowRfc5890(string name, bool expected) => Assert.Equal(expected, HostName.FollowsRfc5890(name));

    // Computed with Python's uuid module over the canonical JSON of section 2.9. The third one is also in the
    // OASIS repository cti-stix-elevator.
    [Theory]
    [InlineData("198.51.100.3", "ipv4-addr--28bb3599-77cd-5a82-a950-b5bc3caf07c4")]
    [InlineData("198.51.100.0/24", "ipv4-addr--1ea47840-aa39-5aa8-b4a2-cd203eb6662a")]
    [InlineData("example.com", "domain-name--bedb4899-d24b-5401-bc86-8f6b4cc18ec7")]
    [InlineData("https://example.com/research/index.html", "url--47c3cf9a-5027-5bf0-997a-017c7edc7c55")]
    [InlineData("john@example.com", "email-addr--7165e2a9-671f-585d-b1e1-ca59c671d934")]
    public void ObservablesHaveTheSameIdEverywhere(string value, string id)
    {
        Assert.Contains($"\"{id}\"", Build(new[] { value }));
        Assert.Equal(id, StixFormat.ObservableId(Make.Indicator(value).Type, value));
    }

    [Fact]
    public void OtherObjectsHaveRandomIds()
    {
        string[] Ids() => [.. JsonNode.Parse(Build(new[] { "example.com", "CVE-2026-31337" }))!["objects"]!.AsArray().Select(one => (string)one!["id"]!)];
        var (first, second) = (Ids(), Ids());
        Assert.Equal(4, first.Length);
        Assert.Equal(["domain-name--bedb4899-d24b-5401-bc86-8f6b4cc18ec7"], first.Intersect(second));
    }

    [Theory]
    [InlineData("a", "\"a\"")]
    [InlineData("\"\\/\b\t\n\f\r\u0001\u007f\u00e9\u2028", "\"\\\"\\\\/\\b\\t\\n\\f\\r\\u0001\u007f\u00e9\u2028\"")]
    public void CanonicalJsonFollowsRfc8785(string value, string expected) => Assert.Equal(expected, StixFormat.Canonical(value));

    [Theory]
    [InlineData(IndicatorType.Url, "http://example.com/it's\\x", "[url:value = 'http://example.com/it\\'s\\\\x']")]
    [InlineData(IndicatorType.IPv4, "203.0.113.0/24", "[ipv4-addr:value ISSUBSET '203.0.113.0/24']")]
    [InlineData(IndicatorType.Sha256, "00ff", "[file:hashes.'SHA-256' = '00ff']")]
    public void PatternsAreEscaped(IndicatorType type, string value, string pattern)
    {
        Assert.Equal(pattern, StixFormat.Pattern(type, value));
        Assert.Equal((type, value), StixFormat.SingleValue(pattern));
    }

    [Theory]
    [InlineData("[url:value='http://a.example/']", "http://a.example/")]
    [InlineData(" [ URL:value == 'x' ] ", "x")]
    [InlineData("[url:value = 'a' OR url:value = 'b']", null)]
    [InlineData("[url:value = 'a'] AND [url:value = 'b']", null)]
    [InlineData("[url:value != 'a']", null)]
    [InlineData("[url:value LIKE 'a%']", null)]
    [InlineData("[url:value = 'a", null)]
    [InlineData("[url:value = 'a]", null)]
    [InlineData("[process:name = 'a']", null)]
    [InlineData("[url:value]", null)]
    [InlineData("[", null)]
    [InlineData("[]", null)]
    [InlineData("", null)]
    public void OnlyOneComparisonHasAValue(string pattern, string? value) => Assert.Equal(value, StixFormat.SingleValue(pattern)?.Value);

    /// <summary>The producer says what a value is. In running text the same value would be something else or nothing.</summary>
    [Theory]
    [InlineData("domain-name", "T1566", IndicatorType.Domain, "t1566", IndicatorHints.NonPublicHost)]
    [InlineData("domain-name", "Paint.NET", IndicatorType.Domain, "paint.net", IndicatorHints.None)]
    [InlineData("domain-name", "exa\u200Bmple[.]corp", IndicatorType.Domain, "example.corp", IndicatorHints.UnlistedSuffix | IndicatorHints.HiddenCharacters)]
    [InlineData("domain-name", "203.0.113.5", IndicatorType.IPv4, "203.0.113.5", IndicatorHints.NonPublicHost)]
    [InlineData("ipv4-addr", "2606:4700::1111", IndicatorType.IPv6, "2606:4700::1111", IndicatorHints.None)]
    [InlineData("ipv4-addr", "1.2.3.4/32", IndicatorType.IPv4, "1.2.3.4", IndicatorHints.None)]
    [InlineData("url", "1.2.3.0/24", IndicatorType.IPv4, "1.2.3.0/24", IndicatorHints.None)]
    [InlineData("url", "example.com", IndicatorType.Url, "http://example.com/", IndicatorHints.AssumedScheme)]
    [InlineData("url", " https://example.com/a b\n", IndicatorType.Url, "https://example.com/a%20b", IndicatorHints.None)]
    [InlineData("email-addr", "Bounce+ana=example.com@list.example.com", IndicatorType.Email, "bounce+ana=example.com@list.example.com", IndicatorHints.None)]
    [InlineData("email-addr", "ops@intranet", IndicatorType.Email, "ops@intranet", IndicatorHints.NonPublicHost)]
    [InlineData("file:hashes.MD5", "01234567890123456789012345678901", IndicatorType.Md5, "01234567890123456789012345678901", IndicatorHints.None)]
    [InlineData("file:hashes.'SHA-1'", "0000000000000000000000000000000000000000", IndicatorType.Sha1, "0000000000000000000000000000000000000000", IndicatorHints.None)]
    [InlineData("file:hashes.SHA256", "AA000000000000000000000000000000000000000000000000000000000000AA", IndicatorType.Sha256, "aa000000000000000000000000000000000000000000000000000000000000aa", IndicatorHints.None)]
    public void DeclaredTypesCount(string property, string value, IndicatorType type, string normalized, IndicatorHints hints)
    {
        foreach (var found in ReadBoth(property, value))
        {
            Assert.NotNull(found);
            Assert.Equal((type, normalized, hints, value.Trim(), value.Contains('[')), (found.Type, found.Normalized, found.Hints, found.Value, found.IsDefanged));
        }
    }

    [Theory]
    [InlineData("domain-name", "T1566.001")] // A technique. A name cannot end in a number.
    [InlineData("domain-name", "co.uk")] // Match Indicators could use it for every name below it.
    [InlineData("domain-name", "CVE-2026-31337 example.com")]
    [InlineData("domain-name", "")]
    [InlineData("url", "javascript:alert(1)")]
    [InlineData("url", "file:///c:/x")]
    [InlineData("email-addr", "Ana <ana@example.com>")]
    [InlineData("email-addr", "@example.com")]
    [InlineData("ipv4-addr", "T1566")]
    [InlineData("file:hashes.MD5", "0123456789abcdef0123456789abcdef01234567")] // SHA-1.
    [InlineData("file:hashes.'SHA-1'", "example.com")]
    [InlineData("file:hashes.'SHA3-256'", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("x-custom", "example.com")]
    public void ValuesThatDoNotFitAreSkipped(string property, string value) => Assert.All(ReadBoth(property, value), Assert.Null);

    // Reads a value as an object and as a pattern.
    private static Indicator?[] ReadBoth(string property, string value)
    {
        bool hash = property.StartsWith("file:", StringComparison.Ordinal);
        var item = new JsonObject { ["type"] = hash ? "file" : property, ["id"] = "file--1" };
        if (hash)
            item["hashes"] = new JsonObject { [property[12..].Trim('\'')] = value };
        else
            item["value"] = value;
        var pattern = new JsonObject
        {
            ["type"] = "indicator", ["id"] = "indicator--2", ["pattern_type"] = "stix",
            ["pattern"] = $"[{(hash ? property : property + ":value")} = '{value}']"
        };
        var both = new[] { item, pattern }.Select(one => Parse(new JsonObject { ["type"] = "bundle", ["objects"] = new JsonArray(one) }.ToJsonString())).ToArray();
        Assert.Equal(((Indicator[])both[0]["Indicators"]).Length == 0 ? ["file--1"] : [], (string[])both[0]["SkippedIds"]);
        return [((Indicator[])both[0]["Indicators"]).SingleOrDefault(), Assert.Single((StixIndicator[])both[1]["Patterns"]).Value];
    }

    [Fact]
    public void ForeignBundlesAreReadWithCare()
    {
        var outputs = Parse("""
            {
              "more": false,
              "objects": [
                { "type": "indicator", "id": "indicator--1", "pattern_type": "stix", "pattern": "[domain-name:value = 'bad.example.com']", "confidence": 80,
                  "indicator_types": ["malicious-activity", 7], "valid_from": "2026-12-01T10:00:00+02:00", "object_marking_refs": ["marking-definition--f88d31f6-486f-44da-b317-01333bde0b82"] },
                { "type": "indicator", "id": "indicator--2", "pattern_type": "stix", "pattern": "[ipv4-addr:value = '203.0.113.7']", "revoked": true },
                { "type": "ipv4-addr", "id": "ipv4-addr--3", "value": "203.0.113.7" },
                { "type": "indicator", "id": "indicator--4", "pattern_type": "stix", "pattern": "[domain-name:value = 'good.example.com']", "indicator_types": ["benign"] },
                { "type": "indicator", "id": "indicator--5", "pattern_type": "yara", "pattern": "rule a { condition: true }", "object_marking_refs": ["marking-definition--own"] },
                { "type": "file", "id": "file--6", "name": "a.exe", "hashes": { "MD5": "0123456789ABCDEF0123456789ABCDEF", "TLSH": "x", "SSDEEP": 4 } },
                { "type": "file", "id": "file--12", "hashes": { "SHA3-256": "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff", "sha1": "00112233445566778899aabbccddeeff00112233", "SHA-256": "00112233445566778899aabbccddeeff" } },
                { "type": "file", "id": "file--7", "name": "b.exe" },
                { "type": "vulnerability", "id": "vulnerability--8", "name": "CVE-2026-31337" },
                { "type": "attack-pattern", "id": "attack-pattern--9", "name": "Phishing", "external_references": [ { "source_name": "mitre-attack", "external_id": "T1566" }, { "source_name": "capec", "external_id": "CAPEC-163" } ] },
                { "type": "x-custom", "id": "x-custom--10", "value": [] },
                { "type": "relationship", "id": "relationship--11", "relationship_type": "indicates", "source_ref": "indicator--1", "target_ref": "x-custom--10" },
                { "type": "marking-definition", "id": "marking-definition--own", "extensions": { "extension-definition--60a3c5c5-0d10-413e-aab3-9e08dde9e88d": { "tlp_2_0": "amber+strict" } } },
                { "type": "marking-definition", "id": "marking-definition--own" },
                { "type": 5 }, 7, null, "text", []
              ]
            }
            """);
        Assert.Equal(["bad.example.com", "0123456789abcdef0123456789abcdef", "00112233445566778899aabbccddeeff00112233", "CVE-2026-31337", "T1566"], ((Indicator[])outputs["Indicators"]).Select(one => one.Normalized));
        var patterns = (StixIndicator[])outputs["Patterns"];
        Assert.Equal([1, 2, 4, 5], patterns.Select(one => int.Parse(one.Id[11..])));
        Assert.Equal((80, TlpLevel.Amber, new DateTime(2026, 12, 1, 8, 0, 0)), (patterns[0].Confidence, patterns[0].Tlp, patterns[0].ValidFrom));
        Assert.Equal(["malicious-activity"], patterns[0].IndicatorTypes);
        Assert.Equal((true, "203.0.113.7", null), (patterns[1].IsRevoked, patterns[1].Value?.Normalized, patterns[1].Confidence));
        Assert.Equal((null, TlpLevel.AmberStrict), (patterns[3].Value, patterns[3].Tlp));
        Assert.Equal(TlpLevel.AmberStrict, outputs["Tlp"]);
        Assert.Equal(new StixRelationship { Id = "relationship--11", Type = "indicates", SourceId = "indicator--1", TargetId = "x-custom--10" },
            Assert.Single((StixRelationship[])outputs["Relationships"]));
        Assert.Equal(["file--7", "x-custom--10"], ((string[])outputs["SkippedIds"]).Where(one => one.Length != 0));
    }

    /// <summary>A TAXII server returns every version of an object for match[version]=all. The last one counts, wherever it is.</summary>
    [Theory]
    [InlineData("\"revoked\": true", false)]
    [InlineData("\"revoked\": true", true)]
    [InlineData("\"indicator_types\": [\"benign\"]", false)]
    [InlineData("\"indicator_types\": [\"benign\"]", true)]
    public void OnlyTheLatestVersionCounts(string change, bool newestFirst)
    {
        const string red = "\"object_marking_refs\": [\"marking-definition--e828b379-4e03-4974-9ac4-e53a884c97c1\"]";
        string Indicator(string modified, string more) =>
            $$"""{ "type": "indicator", "id": "indicator--1", "modified": "{{modified}}", "pattern_type": "stix", "pattern": "[ipv4-addr:value = '9.9.9.9']", {{more}} }""";
        string Relationship(string modified, string more) =>
            $$"""{ "type": "relationship", "id": "relationship--{{more.Length}}", "modified": "{{modified}}", "relationship_type": "{{modified}}", {{more}} }""";
        string[] objects = [Indicator("2026-01-01T00:00:00.000Z", red), Indicator("2026-02-01T00:00:00.000Z", change),
            Relationship("2026-01-01T00:00:00Z", "\"x\": 1"), Relationship("2026-02-01T00:00:00Z", "\"x\": 2"),
            Relationship("2026-03-01T00:00:00Z", "\"revoked\": true")];
        var outputs = Parse($$"""{ "more": true, "objects": [ {{string.Join(",", newestFirst ? Enumerable.Reverse(objects) : objects)}} ] }""");
        Assert.Empty((Indicator[])outputs["Indicators"]);
        Assert.Equal(change.Contains("revoked"), Assert.Single((StixIndicator[])outputs["Patterns"]).IsRevoked);
        Assert.Equal("2026-02-01T00:00:00Z", Assert.Single((StixRelationship[])outputs["Relationships"]).Type);
        Assert.Equal(TlpLevel.None, outputs["Tlp"]);
        Assert.Single((string[])outputs["SkippedIds"]);
    }

    [Theory]
    [InlineData("marking-definition--e828b379-4e03-4974-9ac4-e53a884c97c1", TlpLevel.Red)]
    [InlineData("marking-definition--unknown", TlpLevel.Green)]
    public void GranularMarkingsCount(string marking, TlpLevel expected)
    {
        var outputs = Parse($$"""
            { "type": "bundle", "objects": [ { "type": "indicator", "id": "indicator--1", "pattern_type": "stix", "pattern": "[url:value = 'http://a.example/']",
              "object_marking_refs": ["marking-definition--bab4a63c-aed9-4cf5-a766-dfca5abac2bb"],
              "granular_markings": [ { "lang": "en", "selectors": ["name"] }, 5, { "marking_ref": "{{marking}}", "selectors": ["pattern"] } ] } ] }
            """);
        Assert.Equal((expected, expected), ((TlpLevel)outputs["Tlp"], Assert.Single((StixIndicator[])outputs["Patterns"]).Tlp));
    }

    [Fact]
    public void BrokenBundlesFailWithoutTheirContent()
    {
        Assert.Throws<ArgumentException>(() => Parse(" "));
        Assert.DoesNotContain("secret", Assert.Throws<FormatException>(() => Parse("{ secret }")).ToString());
        Assert.Throws<FormatException>(() => Parse("[]"));
        Assert.Throws<FormatException>(() => Parse("{\"type\":\"report\"}"));
        Assert.Throws<FormatException>(() => Parse("{\"type\":\"bundle\",\"objects\":{}}"));
        Assert.Throws<FormatException>(() => Parse(new string('[', 5000)));
        Assert.Throws<ArgumentException>(() => StixReader.Read(new string(' ', StixReader.MaxLength) + "{}"));
        // The message of a TAXII 2.1 server for a wrong password is no empty feed.
        Assert.Throws<FormatException>(() => Parse("{\"title\":\"Unauthorized\",\"http_status\":\"401\"}"));
        Assert.Throws<FormatException>(() => Parse("{\"type\":5}"));
        foreach (string empty in new[] { "{\"type\":\"bundle\"}", "{}", "{\"more\":false}", "{\"objects\":[]}" })
            Assert.Empty((Indicator[])Parse(empty)["Indicators"]);
    }

    [Fact]
    public void BuildRejectsWrongInputs()
    {
        Assert.Contains("Item 1", Assert.Throws<ArgumentException>(() => Build(new[] { "example.com", "private note" })).Message);
        // The OASIS schema rejects a UUID without a version or variant of RFC 4122.
        foreach (string id in new[] { "Contoso", "identity--00000000-0000-0000-0000-000000000000", "identity--c3f2a1b0-5d5e-7e0f-9f34-6d0f5f2b7a11",
            "identity--c3f2a1b0-5d5e-4e0f-cf34-6d0f5f2b7a11", "identity--c3f2a1b0-5d5e-4e0f-9f34-6d0f5f2b7a11 ", "report--c3f2a1b0-5d5e-4e0f-9f34-6d0f5f2b7a11" })
            Assert.Throws<ArgumentException>(() => Build(new[] { "example.com" }, configure: one => one.CreatedBy = id));
        Assert.Throws<ArgumentException>(() => Build(new[] { "example.com" }, (TlpLevel)9));
        Assert.Throws<ArgumentException>(() => Build(new[] { "example.com" }, configure: one => one.ValidUntil = new DateTime(2020, 1, 1)));
        // An indicator from the workflow itself is checked like a text.
        foreach (var one in new Indicator[]
        {
            new() { Type = IndicatorType.Email, Normalized = "first..last@example.com" }, new() { Type = IndicatorType.Email, Normalized = "ops,it@example.com" },
            new() { Type = IndicatorType.Md5, Normalized = "123" }, new() { Type = IndicatorType.Cve }, new() { Type = IndicatorType.Url, Normalized = null! }
        })
            Assert.Contains($"Item 1 of Indicators is no valid {one.Type} value", Assert.Throws<ArgumentException>(() => Build(new object[] { "example.com", one })).Message);
        Assert.Throws<ArgumentException>(() => Build("first..last@example.com"));
    }

    /// <summary>
    /// Joins the files into one schema, because the engine reads no other files. Every file becomes a definition
    /// and every reference points to it.
    /// </summary>
    private static string LoadSchema()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Data", "stix2.1", "schemas");
        var definitions = new JsonObject();
        foreach (string path in Directory.GetFiles(root, "*.json", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(path);
            var schema = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            schema.Remove("$id");
            schema.Remove("$schema");
            Redirect(schema, name);
            definitions.Add(name, schema);
        }
        Assert.Equal(57, definitions.Count);
        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$ref"] = "#/$defs/bundle.json",
            ["$defs"] = definitions
        }.ToJsonString();
    }

    private static void Redirect(JsonNode? node, string file)
    {
        if (node is JsonArray list)
        {
            foreach (var one in list)
                Redirect(one, file);
        }
        else if (node is JsonObject schema)
        {
            if (schema["$ref"] is JsonValue value && value.GetValueKind() == JsonValueKind.String)
            {
                string target = (string)value!;
                string[] parts = target.Split('#');
                schema["$ref"] = $"#/$defs/{(parts[0].Length == 0 ? file : Path.GetFileName(parts[0]))}{(parts.Length > 1 ? parts[1] : "")}";
            }
            foreach (var (_, one) in schema.ToList())
                Redirect(one, file);
        }
    }
}
