using System.Diagnostics;
using System.Security;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using Xunit;

namespace Super.DataProtection.Activities.Tests;

#pragma warning disable SUPEREXP001
public sealed class RedactTests
{
    private const string Card = "4111 1111 1111 1111";
    private static readonly string GitHub = "ghp" + "_" + new string('x', 36);

    // Telemetry redaction and the activities see the same texts.
    public static TheoryData<string> Corpus => new()
    {
        "", "Nothing to hide in order 17.", $"Paid with {Card} today.", "Ask ana@example.org or résumé+x@example.org.",
        "IBAN GB82 WEST 1234 5698 7654 32, reference 4111 1111 1111 1112", $"token={GitHub};",
        "eyJhbGciOiJub25lIn0.eyJzdWIiOiJ0ZXN0In0.c2lnbmF0dXJl", "https://example.org/?sig=abc%2Bdef%3D&sv=1",
        "-----BEGIN PRIVATE KEY-----\nexample\n-----END PRIVATE KEY-----\nana@example.org", "AccountKey=example+/=;next",
        $"{Card}@example.org", "\ud83d\ude00 ana@example.org \ud83d", new string('x', 1_000_001),
        string.Join(",", Enumerable.Repeat("4111111111111111", 257))
    };

    private static (string Text, SensitiveFinding[] Findings) Redact(string text, string[]? detectors = null, string[]? patterns = null)
    {
        var outputs = Make.Run(new RedactText { Text = text, Detectors = new(_ => detectors!), Patterns = new(_ => patterns!) });
        return ((string)outputs["RedactedText"], (SensitiveFinding[])outputs["Findings"]);
    }

    private sealed class Settings(string policy) : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            object? found = key switch
            {
                SuperExtensionsSettingKeys.RedactionPolicy => policy,
                SuperExtensionsSettingKeys.RedactionHmacKey => "asset:Billing",
                _ => null
            };
            value = found is T typed ? typed : default!;
            return found is T;
        }
    }

    private static ValueRedaction Telemetry(string policy) => ValueRedaction.FromSettings(new RunConfiguration(new Settings(policy),
        credentials: new Dictionary<string, SecureString> { ["Billing"] = Make.Secret(Make.Key) }));

    [Theory]
    [MemberData(nameof(Corpus))]
    public void FindsAndReplacesTheSameAsTelemetry(string text)
    {
        var telemetry = Telemetry("""{"mode":"mask"}""");
        var (redacted, findings) = Redact(text);
        Assert.Equal(telemetry.Redact(text), redacted);
        Assert.Equal(telemetry.Counts.OrderBy(pair => pair.Key),
            findings.GroupBy(one => one.Type).Select(group => KeyValuePair.Create(group.Key, (long)group.Count())).OrderBy(pair => pair.Key));
        Assert.Equal(RedactionDetectors.Default.Find(text).Select(match => (match.Detector, match.Index, match.Length)),
            findings.Select(one => (one.Type, one.Offset, one.Length)));
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void HashForJoinMatchesTheTelemetryPseudonymOfEachFinding(string text)
    {
        var findings = Redact(text).Findings;
        var expected = text;
        foreach (var one in Enumerable.Reverse(findings))
            expected = expected.Remove(one.Offset, one.Length).Insert(one.Offset,
                one.Type == "limit" ? "[redacted]" : Make.Hash(text.Substring(one.Offset, one.Length)));
        Assert.Equal(Telemetry("""{"mode":"hmac"}""").Redact(text), expected);
    }

    // Telemetry writes JSON again after a finding, so only the content can be compared.
    public static TheoryData<string> JsonCorpus => new()
    {
        """{"order":17,"note":"nothing to hide"}""", """{"mail":"ana@example.org"}""", """{"mail":"ana\u0040example.org"}""",
        """{"mail":"r\u00e9sum\u00e9@example.org","city":"K\u00f6ln"}""", """{"note":"4111\u00201111\u00201111\u00201111"}""",
        $$"""{"value1":"{{GitHub.Replace("_", "\\u005f")}}"}""", """{"note":"Reply to:\nana@example.org\nThanks"}""",
        """{"card":4111111111111111,"other":[-4111111111111111,1.5e3]}""", """["AccountKey=example+/=","-----BEGIN PRIVATE KEY-----\nexample"]""",
        """{"first":"\u0061na@example.org","iban":"GB82 WEST 1234 5698 7654 32"}""", " \uFEFF[\"ana@example.org\",]".TrimStart(),
        """{"body":"{\"mail\":\"r\\u00e9sum\\u00e9@example.org\",\"card\":4111111111111111}"}""",
        "[" + string.Join(",", Enumerable.Repeat("\"ana@example.org\"", 300)) + "]",
        $$"""["{{string.Join(",", Enumerable.Repeat("4111111111111111", 257))}}","ana@example.org"]"""
    };

    [Theory]
    [MemberData(nameof(JsonCorpus))]
    public void ReadsJsonLikeTelemetryAndKeepsItValid(string text)
    {
        var telemetry = Telemetry("""{"mode":"mask"}""");
        var (redacted, findings) = Redact(text);
        Assert.Equal(Content(telemetry.Redact(text)!), Content(redacted));
        Assert.Equal(telemetry.Counts.OrderBy(pair => pair.Key),
            findings.GroupBy(one => one.Type).Select(group => KeyValuePair.Create(group.Key, (long)group.Count())).OrderBy(pair => pair.Key));
        if (findings.Length == 0) Assert.Equal(text, redacted);

        static string Content(string json) => JsonNode.Parse(json.TrimStart('\uFEFF'),
            documentOptions: new() { AllowTrailingCommas = true })!.ToJsonString();
    }

    [Fact]
    public void JsonOutsideTheFindingsStaysAsItWas()
    {
        const string text = """
            { // from ana@example.org
              "note": "K\u00f6ln\nr\u00e9sum\u00e9@example.org\n",
              "card": 4111111111111111, /* 4111 1111 1111 1111 */ "tag": "a\/b" }
            """;
        var (redacted, findings) = Redact(text);
        Assert.Equal("""
            { // from [redacted]
              "note": "K\u00f6ln\n[redacted]\n",
              "card": "411111******1111", /* [redacted] */ "tag": "a\/b" }
            """, redacted);
        Assert.Equal(["ana@example.org", """r\u00e9sum\u00e9@example.org""", "4111111111111111", "4111 1111 1111 1111"],
            findings.Select(one => text.Substring(one.Offset, one.Length)));
    }

    // Without its backslash, u0020@example.org looks like an address.
    [Theory]
    [InlineData("""{"x":"\u0020@example.org"}""")]
    [InlineData("""{"x":"first\n@example.org"}""")]
    [InlineData("""{"x":"\\\u0020@example.org","\t@example.org":1}""")]
    public void AnEscapeSequenceIsNoPartOfAValue(string text)
    {
        Assert.Equal((text, 0), (Redact(text).Text, Redact(text).Findings.Length));
        // An expression also searches the text as written. It then hides the whole sequence.
        var (redacted, findings) = Redact(text, [], ["[a-z0-9]+@example"]);
        using var document = JsonDocument.Parse(redacted);
        Assert.DoesNotContain("@example", redacted);
        Assert.All(findings, one => Assert.Equal("regex-1", one.Type));
    }

    [Theory]
    [InlineData("""["a\u0040b"]""", "0b", """["a[redacted]"]""")]
    [InlineData("""["a\u0040b"]""", "a.u", """["[redacted]b"]""")]
    [InlineData("""["a\nb"]""", "nb", """["a[redacted]"]""")]
    [InlineData("""["a\\nb"]""", "nb", """["a\\[redacted]"]""")]
    [InlineData("""["a\\\nb"]""", "nb", """["a\\[redacted]"]""")]
    public void AnExpressionHidesWholeEscapeSequences(string text, string pattern, string expected) =>
        Assert.Equal(expected, Redact(text, [], [pattern]).Text);

    [Theory]
    [InlineData("""{"mail":"ana\u0040example.org"} /* note */""", """{"mail":"[redacted]"} /* note */""")]
    [InlineData("""["ana\u0040example.org"] // see https://example.org""", """["[redacted]"] // see https://example.org""")]
    [InlineData("\"ana\\u0040example.org\"\n// ana@example.org\n", "\"[redacted]\"\n// [redacted]\n")]
    // A finding can reach up to the delimiters of a comment. They belong to the JSON text.
    [InlineData("""/*AccountKey=abc*/{"x":1}""", """/*[redacted]*/{"x":1}""")]
    [InlineData("//AccountKey=abc\r\n{\"x\":1}", "//[redacted]\r\n{\"x\":1}")]
    [InlineData("""{"x":1}//AccountKey=abc""", """{"x":1}//[redacted]""")]
    [InlineData("""{/**/"x":"ana@example.org"//""" + "\n}", """{/**/"x":"[redacted]"//""" + "\n}")]
    public void CommentsKeepTheirDelimiters(string text, string expected) => Assert.Equal(expected, Redact(text).Text);

    [Fact]
    public void ACommentWithTooManyCandidatesKeepsItsDelimiters()
    {
        var many = string.Join(",", Enumerable.Repeat(Card, 257));
        Assert.Equal("""/*[redacted]*/{"x":1}""", Redact("/*" + many + "*/{\"x\":1}").Text);
        Assert.Equal("//[redacted]\n{\"x\":1}", Redact("//" + many + "\n{\"x\":1}").Text);
    }

    // Super's telemetry also hides a value because of its name. In business data "orderKey" is not a secret.
    [Fact]
    public void ANameIsSearchedButDoesNotHideItsValue()
    {
        const string text = """{"password":"hunter2","orderKey":"17","ana@example.org":3}""";
        Assert.Equal("""{"password":"hunter2","orderKey":"17","[redacted]":3}""", Redact(text).Text);
        Assert.Equal("""{"password":"[redacted]","orderKey":"[redacted]","[redacted]":"[redacted]"}""",
            Telemetry("""{"mode":"mask"}""").Redact(text));
    }

    [Theory]
    [InlineData("""{"mail":"ana\u0040example.org","note":"cut o""")]
    [InlineData("{\"mail\":\"ana\\u0040example.org\"}\n{\"mail\":\"ana\\u0040example.org\"}")]
    [InlineData("""["\ud83d","\u0040"] and more""")]
    public void UnreadableJsonWithEscapesIsWithheld(string text)
    {
        var (redacted, findings) = Redact(text);
        Assert.Equal("[redacted]", redacted);
        Assert.Equal($"limit at 0, length {text.Length}", Assert.Single(findings).ToString());
        Assert.DoesNotContain("example", Telemetry("""{"mode":"mask"}""").Redact(text));
    }

    // Each level writes the escape of the level inside it once more, so the pattern would never match below the last one.
    [Fact]
    public void JsonBelowTheLastReadLevelIsWithheld()
    {
        string text = "CUSTOMER-\n123456";
        for (int level = 1; level <= 7; level++)
        {
            text = JsonSerializer.Serialize(text);
            var (redacted, findings) = Redact(text, patterns: [@"CUSTOMER-\s*\d{6}"]);
            Assert.DoesNotContain("123456", redacted);
            Assert.Equal(level <= 5 ? "regex-1" : "limit", Assert.Single(findings).Type);
            // The levels around the value are still JSON.
            int read = 0;
            for (; redacted.StartsWith('"'); read++) redacted = JsonSerializer.Deserialize<string>(redacted)!;
            Assert.Equal("[redacted]", redacted);
            Assert.Equal(Math.Min(level, 5), read);
        }
    }

    // Each value has its own limit, so a document with many of them would add up to many minutes.
    [Fact]
    public void ManySlowValuesDoNotAddUp()
    {
        string text = JsonSerializer.Serialize(Enumerable.Repeat(new string('a', 500) + "!", 300));
        var one = TimeSpan.FromMilliseconds(100);
        var watch = Stopwatch.StartNew();
        var (redacted, findings) = TextRedaction.Run(text, new(["^(a+)+$"], null, one), new(["^(a+)+$"], [], one), TimeSpan.FromMilliseconds(300));
        Assert.Equal("[redacted]", redacted);
        Assert.Equal(new RedactionMatch("limit", 0, text.Length), Assert.Single(findings));
        // All 300 values take 30 seconds.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));
        // Without a slow value, the same document has no finding.
        Assert.Empty(TextRedaction.Run(text, new(["^b+$"], null, RedactText.TimeLimit), new(["^b+$"], [], RedactText.TimeLimit), RedactText.TotalLimit).Findings);
    }

    [Fact]
    public void OtherUnreadableJsonIsSearchedAsText()
    {
        Assert.Equal("""{"mail":"[redacted]","note":"cut o""", Redact("""{"mail":"ana@example.org","note":"cut o""").Text);
        Assert.Equal("[INFO] [redacted] in C:\\temp", Redact("[INFO] ana@example.org in C:\\temp").Text);
        Assert.Equal("[\"\uD83D\",\"[redacted]\"]", Redact("[\"\uD83D\",\"ana@example.org\"]").Text);
    }

    [Fact]
    public void AMatchAcrossSeveralValuesHidesEachOfThem()
    {
        const string text = """{"customer":"C-17","mail":"ana@example.org","card":"4111111111111111"}""";
        // The email address must not keep the pattern from running.
        Assert.Equal("""{"[redacted]":"[redacted]","mail":"[redacted]","card":"411111******1111"}""", Redact(text, patterns: ["\"customer\":\"[^\"]+\""]).Text);
        var (redacted, findings) = Redact(text, patterns: ["C-17.*org\",\"card\":\"4111"]);
        Assert.Equal("""{"customer":"[redacted]","[redacted]":"[redacted]","[redacted]":"[redacted]"}""", redacted);
        // The finding goes from the customer number to the end of the card number.
        Assert.Equal(["overlap at 13, length 55"], findings.Select(one => one.ToString()));
        Assert.Equal(["regex-1", "email", "card"], Redact(text, patterns: ["C-[0-9]+"]).Findings.Select(one => one.Type));
        // The first match ends where the address starts, and the second one follows it. They stay three findings.
        Assert.Equal(["regex-1", "email", "regex-2"],
            Redact("""{"mail":"ana@example.org","id":"C-17"}""", patterns: ["\"mail\":\"", "\"id\":\"C"]).Findings.Select(one => one.Type));
        Assert.Equal("[redacted]", Redact(text, patterns: ["[a-z]?"]).Text);
        // The first pattern widens the card, and the second one then touches both values.
        (redacted, findings) = Redact("""{"card":"4111 1111 1111 1111","mail":"ana@example.org"}""", patterns: ["\"card\":\"4111", "1111\",\"mail\":\"ana"]);
        Assert.Equal("""{"[redacted]":"[redacted]","[redacted]":"[redacted]"}""", redacted);
        // The finding starts with the quotation mark of the first match and ends with the address.
        Assert.Equal(["overlap at 1, length 52"], findings.Select(one => one.ToString()));
        // The same holds for JSON inside a string, at each level.
        string Wrap(string json) => JsonSerializer.Serialize(new { body = json });
        foreach (string name in new[] { "mail", "note" })
        {
            string inner = """{"customer":"C-17","NAME":"ana@example.org"}""".Replace("NAME", name);
            string hidden = """{"[redacted]":"[redacted]","NAME":"[redacted]"}""".Replace("NAME", name);
            Assert.Equal(Wrap(Wrap(hidden)), Redact(Wrap(Wrap(inner)), patterns: ["\"customer\":\"[^\"]+\""]).Text);
        }
    }

    [Theory]
    [InlineData("""{"ok":true}""", "true", """{"ok":"[redacted]"}""")]
    [InlineData("""{"ok":null, "no":false}""", ":null", """{"ok":"[redacted]", "no":false}""")]
    [InlineData("""{"card":4111111111111111}""", "(?<=:)4111", """{"card":"[redacted]"}""")]
    [InlineData("""{"id":4711}""", "(?<=:)47", """{"id":"[redacted]11"}""")]
    [InlineData("[1,-2.5e+3,4]", ",-2.5", """[1,"[redacted]e+3",4]""")]
    [InlineData("""{"a":1/*b*/}""", @"1/\*b\*", """{"a":"[redacted]"/*[redacted]*/}""")]
    [InlineData("""{"a":[1,"b"],"":""}""", "(?s).+", """{"[redacted]":["[redacted]","[redacted]"],"":""}""")]
    // At the outer level, the text of the inner document has one more backslash.
    [InlineData("""{"body":"{\"a\\nb\":[4711,true]}"}""", "nb", """{"body":"{\"a[redacted]\":[4711,true]}"}""")]
    [InlineData("""{"body":"{\"a\\nb\":[4711,true]}"}""", """b\\":\[4711,tr""", """{"body":"{\"a\\n[redacted]\":[\"[redacted]\",\"[redacted]ue\"]}"}""")]
    // Half of an emoji is no valid text.
    [InlineData("[\"a\U0001F600b\"]", @"\uD83D", "[\"a[redacted]b\"]")]
    [InlineData("""{"a":"\ud83d\ude00b"}""", """a":"\\ud83d""", """{"[redacted]":"[redacted]b"}""")]
    [InlineData("""{"a":"\ud83d\ude00b"}""", @"\\ude00", """{"a":"[redacted]b"}""")]
    // Without a name or value there is nothing to hide.
    [InlineData("""{"a":""}""", "[{}:\"]+", """{"a":""}""")]
    public void AnExpressionKeepsJsonValid(string text, string pattern, string expected)
    {
        var (redacted, findings) = Redact(text, patterns: [pattern]);
        Assert.Equal(expected, redacted);
        Assert.Equal(redacted != text, findings.Length > 0);
    }

    // Any part of a document can be a pattern. Its text must be gone, and each level must still be JSON.
    [Fact]
    public void EveryPartOfADocumentCanBeHidden()
    {
        var random = new Random(17);
        string Value(int depth) => random.Next(depth > 3 ? 4 : 7) switch
        {
            0 => random.Next(-99, 99999).ToString(), 1 => "true", 2 => "null",
            4 => "[" + string.Join(", ", Enumerable.Range(0, random.Next(4)).Select(_ => Value(depth + 1))) + "]",
            5 => "{" + string.Join(",", Enumerable.Range(0, random.Next(4)).Select(_ => Text(depth + 1) + ":" + Value(depth + 1))) + "}",
            6 => JsonSerializer.Serialize("[" + Value(depth + 1) + "]"),
            _ => Text(depth)
        };
        string[] signs = ["a", "b", " ", "\n", "\"", "\\", "é", "/", "{", ":", ",", "\U0001F600"];
        string Text(int _) => JsonSerializer.Serialize(string.Concat(Enumerable.Range(0, random.Next(6)).Select(_ => signs[random.Next(signs.Length)])),
            random.Next(2) == 0 ? null : new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        // Every level keeps its brackets, and no name or value holds a part any more. Returns the number of inner documents.
        static int Compare(JsonElement before, JsonElement after, string[] parts)
        {
            if (before.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                Assert.Equal(before.ValueKind, after.ValueKind);
                Assert.Equal(Children(before).Count(), Children(after).Count());
                return Children(before).Zip(Children(after), (one, other) => Compare(one, other, parts)).Sum();
            }
            if (before.ValueKind == JsonValueKind.String) Assert.Equal(JsonValueKind.String, after.ValueKind);
            else if (after.ValueKind != JsonValueKind.String) Assert.Equal(before.GetRawText(), after.GetRawText());
            string text = after.ValueKind == JsonValueKind.String ? after.GetString()! : after.GetRawText();
            if (before.ValueKind == JsonValueKind.String && Inner(before.GetString()!) is { } inner) return 1 + Compare(inner, Parse(text), parts);
            Assert.All(parts, part => Assert.DoesNotContain(part, text.Replace("[redacted]", "\u0001"), StringComparison.Ordinal));
            return 0;
        }
        static IEnumerable<JsonElement> Children(JsonElement one) => one.ValueKind == JsonValueKind.Array
            ? one.EnumerateArray() : one.EnumerateObject().SelectMany(pair => new[] { Parse(JsonSerializer.Serialize(pair.Name)), pair.Value });
        // A text such as "" is a document too.
        static JsonElement? Inner(string text)
        {
            try { return text.TrimStart() is { Length: > 1 } trimmed && trimmed[0] is '[' or '"' or '{' or '/' ? Parse(text) : null; }
            catch (JsonException) { return null; }
        }
        static JsonElement Parse(string json)
        {
            using var document = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return document.RootElement.Clone();
        }
        int nested = 0, changed = 0;
        for (int i = 0; i < 3000; i++)
        {
            string text = "[" + Value(0) + "," + Value(0) + "]";
            string[] parts = Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(text.Length))
                .Select(start => text.Substring(start, random.Next(1, Math.Min(12, text.Length - start) + 1))).ToArray();
            string redacted = "";
            SensitiveFinding[] findings;
            try
            {
                (redacted, findings) = Redact(text, [], parts.Select(System.Text.RegularExpressions.Regex.Escape).ToArray());
                nested += Compare(Parse(text), Parse(redacted), parts);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{text} without {string.Join(" and ", parts)} gives {redacted}", error);
            }
            // Nothing is hidden outside the findings. null gets quotation marks around it.
            static string Plain(string json) => json.Replace("\"", "").Replace("\\", "");
            string left = Plain(redacted);
            int from = 0;
            foreach (var one in findings.Append(new("end", text.Length, 0)))
            {
                string same = Plain(text[from..one.Offset]);
                int place = from == 0 ? 0 : one.Offset == text.Length ? left.Length - same.Length : left.IndexOf(same, StringComparison.Ordinal);
                Assert.True(place >= 0 && string.CompareOrdinal(left, place, same, 0, same.Length) == 0,
                    $"{text} without {string.Join(" and ", parts)} gives {redacted} with {string.Join(", ", findings.Select(finding => finding.ToString()))}");
                (from, left) = (one.Offset + one.Length, left[(place + same.Length)..]);
            }
            changed += findings.Length == 0 ? 0 : 1;
        }
        Assert.InRange(nested, 500, int.MaxValue);
        Assert.InRange(changed, 1500, 3000);
    }

    // By default, .NET stops at 64 levels. The escaped quotation mark would then keep the value in the text.
    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(200_000)]
    public void BracketsAroundAValueDoNotMatter(int depth)
    {
        string before = string.Concat(Enumerable.Repeat("[", depth)), after = string.Concat(Enumerable.Repeat("]", depth));
        var (redacted, findings) = Redact(before + "\"CUSTOMER-\\\"123456\"" + after, patterns: ["CUSTOMER-\"[0-9]{6}"]);
        Assert.Equal(before + "\"[redacted]\"" + after, redacted);
        Assert.Equal($"regex-1 at {depth + 1}, length 17", Assert.Single(findings).ToString());
    }

    // Under the limit of telemetry, these texts came back as [redacted] whenever the computer was busy.
    [Fact]
    public void ALongTextDoesNotDependOnTheSpeedOfTheComputer()
    {
        const string head = "Contact ana@example.org\n";
        foreach (var line in new[] { "10017;Bergmann;Teile;14.50;2026-11-03;offen\n", "The supplier confirmed the delivery for the next week. " })
        {
            var text = head + string.Concat(Enumerable.Repeat(line, (999_000 - head.Length) / line.Length));
            using var stop = new CancellationTokenSource();
            var load = Enumerable.Range(0, Environment.ProcessorCount).Select(_ =>
                new Thread(() => { while (!stop.IsCancellationRequested) { } }) { IsBackground = true }).ToList();
            load.ForEach(thread => thread.Start());
            try
            {
                var (redacted, findings) = Redact(text);
                Assert.Equal("email at 8, length 15", Assert.Single(findings).ToString());
                Assert.Equal(text.Length - 15 + "[redacted]".Length, redacted.Length);
            }
            finally { stop.Cancel(); }
        }
    }

    [Fact]
    public void APatternThatNeverEndsWithholdsTheText()
    {
        var watch = Stopwatch.StartNew();
        Assert.Equal("[redacted]", Redact(new string('a', 500) + "!", [], ["^(a+)+$"]).Text);
        Assert.InRange(watch.Elapsed, RedactText.TimeLimit / 2, RedactText.TimeLimit * 3);
    }

    // A fixed result, computed with Python's hmac, shows that every operating system gives the same.
    [Fact]
    public void HashForJoinHasAStableFormat()
    {
        Assert.Equal(Expected, Make.Hash("résumé@example.org"));
        Assert.NotEqual(Expected, Make.Hash("Résumé@example.org"));
        Assert.NotEqual(Expected, Make.Hash("résumé@example.org", Make.OtherKey));
    }

    private const string Expected = "[hmac:42e5bd2f56d4037fa176508938fc9b4ec450f1302789f7bc169119ea075e0c89]";

    [Fact]
    public void FindingsPointToTheValueWithoutHoldingIt()
    {
        var (text, findings) = Redact($"Card {Card}, mail ana@example.org");
        Assert.Equal("Card 411111******1111, mail [redacted]", text);
        Assert.Equal(["card at 5, length 19", "email at 31, length 15"], findings.Select(one => one.ToString()));
    }

    [Fact]
    public void SelectedDetectorsIgnoreEverythingElse()
    {
        var text = $"{Card} ana@example.org {GitHub}";
        Assert.Equal($"{Card} [redacted] {GitHub}", Redact(text, ["email"]).Text);
        Assert.Equal($"411111******1111 ana@example.org [redacted]", Redact(text, ["github", "card"]).Text);
        // Other detectors neither count toward the limit nor merge with the selected ones.
        Assert.Equal("[redacted]", Redact(string.Join(",", Enumerable.Repeat(Card, 257)) + " ana@example.org").Text);
        Assert.EndsWith("1111 [redacted]", Redact(string.Join(",", Enumerable.Repeat(Card, 257)) + " ana@example.org", ["email"]).Text);
        foreach (var name in RedactionDetectors.Names) Redact(text, [name]);
    }

    [Fact]
    public void PatternsAddToTheBuiltInDetectorsOrReplaceThem()
    {
        const string text = "CUSTOMER-123456 ana@example.org";
        string[] patterns = ["CUSTOMER-[0-9]{6}"];
        Assert.Equal("[redacted] [redacted]", Redact(text, patterns: patterns).Text);
        var (replaced, findings) = Redact(text, [], patterns);
        Assert.Equal("[redacted] ana@example.org", replaced);
        Assert.Equal("regex-1", Assert.Single(findings).Type);
        Assert.Equal("CUSTOMER-123456 [redacted]", Redact(text, patterns: []).Text);
    }

    [Fact]
    public void InputsThatWouldProtectNothingAreErrors()
    {
        Assert.Equal("Text", Assert.Throws<ArgumentNullException>(() => Redact(null!)).ParamName);
        Assert.Throws<ArgumentException>(() => Redact("text", []));
        var error = Assert.Throws<ArgumentException>(() => Redact("private text", ["emails"]));
        Assert.Contains("card, iban, email", error.Message);
        Assert.DoesNotContain("private", error.ToString());
        Assert.DoesNotContain("confidential", Assert.Throws<ArgumentException>(() => Redact("text", patterns: ["confidential("])).ToString());
    }
}
#pragma warning restore SUPEREXP001
