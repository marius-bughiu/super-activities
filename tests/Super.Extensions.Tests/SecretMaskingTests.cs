using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text.Json;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001 // The asset provider is experimental.
/// <summary>Secret values that a workflow has read leave no Super text, wherever the workflow writes them.</summary>
public sealed class SecretMaskingTests
{
    // The others change in an address and in JSON text.
    private const string Secret = "Tr0ub4dor-canary", Special = "p@ss \"w<rd>/canary", Foreign = "Größe+Schlüssel \U0001F511/50%2F\\n", Marker = SecretFingerprints.Marker;

    public static TheoryData<string> Secrets => [Secret, Special, Foreign];

    // ---------- the set of values

    [Theory]
    [MemberData(nameof(Secrets))]
    public void EverySpellingIsMasked(string secret)
    {
        var known = new SecretFingerprints();
        known.Add(secret);
        string json = JsonSerializer.Serialize(new { a = secret, b = 1 });
        Assert.Equal($"x{Marker}y", known.Mask($"x{secret}y"));
        Assert.Equal(Marker + Marker, known.Mask(secret + secret));
        Assert.Equal($"https://host/?q={Marker}&n=1", known.Mask($"https://host/?q={Uri.EscapeDataString(secret)}&n=1"));
        Assert.Equal($"q={Marker}", known.Mask($"q={WebUtility.UrlEncode(secret)}"));
        Assert.Equal($"q={Marker}", known.Mask($"q={System.Web.HttpUtility.UrlEncode(secret)}"));
        // .NET shows an address with some of its escapes only. Another program can escape every character and mix the case.
        Assert.Equal($"https://host/?q={Marker}&n=1", known.Mask(new Uri($"https://host/?q={Uri.EscapeDataString(secret)}&n=1").ToString()));
        string all = string.Concat(System.Text.Encoding.UTF8.GetBytes(secret).Select((value, i) => "%" + value.ToString(i % 2 == 0 ? "x2" : "X2")));
        Assert.Equal($"50% of {Marker}%zz", known.Mask($"50% of {all}%zz"));
        Assert.Equal($$"""{"a":"{{Marker}}","b":1}""", known.Mask(json));
        Assert.Equal(secret[..^1], known.Mask(secret[..^1]));
        Assert.Equal(secret.ToUpperInvariant(), known.Mask(secret.ToUpperInvariant()));
    }

    [Fact]
    public void OnlyValuesOfEightCharactersOrMoreAreMasked()
    {
        var known = new SecretFingerprints();
        foreach (object? value in new object?[] { null, "", "1234567", "         ", "+++++++++", 12345678, SafeCaptureTests.SecureText("1234567"), new NetworkCredential("long-user-name", "1234567") })
            known.Add(value);
        Assert.True(known.IsEmpty);
        known.Add("12345678");
        known.Add(SafeCaptureTests.SecureText("abcdefgh"));
        known.Add(new NetworkCredential("long-user-name", "ijklmnop"));
        Assert.Equal($"{Marker} {Marker} {Marker} long-user-name", known.Mask("12345678 abcdefgh ijklmnop long-user-name"));
        Assert.Equal("", known.Mask(""));
    }

    [Fact]
    public void OverlappingValuesBecomeOneMarker()
    {
        var known = new SecretFingerprints();
        foreach (var value in new[] { "abcdefgh", "abcdefghijkl", "ghijklmnop", "aaaaaaaa", "stuvwxyz", "yz012345" }) known.Add(value);
        Assert.Equal($"-{Marker}-{Marker}-", known.Mask($"-abcdefghijklmnop-{new string('a', 24)}-"));
        // Both have the same length.
        Assert.Equal($"-{Marker}-{Marker}{Marker}-", known.Mask("-stuvwxyz012345-yz012345stuvwxyz-"));
    }

    [Fact]
    public void OnlyTheNewestValuesStay()
    {
        var known = new SecretFingerprints();
        for (int i = 0; i < SecretFingerprints.MaxValues; i++) known.Add($"secret value {i:D4}");
        // The workflow reads the oldest one again.
        known.Add("secret value 0000");
        Assert.False(known.Overflowed);
        Assert.True(Knows("secret value 0000") && Knows("secret value 0001"));
        known.Add("one more value");
        Assert.True(known.Overflowed);
        Assert.False(Knows("secret value 0001"));
        Assert.True(Knows("secret value 0000") && Knows("secret value 0002") && Knows("one more value"));
        for (int i = 0; i < SecretFingerprints.MaxValues; i++) known.Add($"newer value {i:D4}");
        Assert.False(Knows("secret value 0000") || Knows("one more value"));
        bool Knows(string value) => known.Mask(value) == Marker;
    }

    [Fact]
    public void NoFieldHoldsAValue()
    {
        var known = new SecretFingerprints();
        known.Add(Secret);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var texts = new List<string>();
        void Walk(object? item)
        {
            if (item is null || !item.GetType().IsPrimitive && !seen.Add(item)) return;
            if (item is string text) texts.Add(text);
            else if (item is char[] characters) texts.Add(new(characters));
            else if (item is byte[] bytes) { texts.Add(System.Text.Encoding.UTF8.GetString(bytes)); texts.Add(System.Text.Encoding.Unicode.GetString(bytes)); }
            else if (item is Array array) foreach (var element in array) Walk(element);
            else if (!item.GetType().IsPrimitive)
                foreach (var field in item.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) Walk(field.GetValue(item));
        }
        Walk(known);
        Assert.True(seen.Count > 5);
        Assert.DoesNotContain(texts, text => text.Contains(Secret[..6]));
    }

    [Fact]
    public void EachRunHasItsOwnKey()
    {
        SecretFingerprints first = new(), second = new();
        first.Add(Secret);
        second.Add(Secret);
        Assert.NotEqual(Key(first), Key(second));
        static byte[] Key(SecretFingerprints known) =>
            (byte[])typeof(SecretFingerprints).GetField("_key", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(known)!;
    }

    [Fact]
    public async Task ReadersSeeEveryValueThatWasAddedBefore()
    {
        var known = new SecretFingerprints();
        known.Add(Secret);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(part => Task.Run(() =>
        {
            for (int i = 0; i < 40; i++)
            {
                known.Add($"part {part} value {i}");
                Assert.Equal($"{Marker} and {Marker}", known.Mask($"part {part} value {i} and {Secret}"));
            }
        })));
    }

    // ---------- the filter

    private static (ValueRedaction Policy, RunConfiguration Run) Known(string? policy = null, params string[] secrets)
    {
        var run = Settings(policy == null ? null : new() { [SuperExtensionsSettingKeys.RedactionPolicy] = policy });
        foreach (var secret in secrets) run.Secrets.Add(secret);
        return (ValueRedaction.FromSettings(run), run);
    }

    private static RunConfiguration Settings(Dictionary<string, string>? inputs = null, IExecutorRuntime? runtime = null, IConfigurationAssetProvider? provider = null) =>
        new(inputs: inputs, runtime: runtime, provider: provider, environment: _ => null, machine: () => new Dictionary<string, string>());

    [Fact]
    public void EveryKindOfValueIsMasked()
    {
        var (policy, _) = Known(null, Secret, "4111222233");
        Assert.Equal($"a {Marker}", policy.Redact("a " + Secret));
        Assert.Equal($"a {Marker}", policy.RedactEventName("a " + Secret));
        Assert.Equal($"System.InvalidOperationException: no {Marker}", policy.Format(new InvalidOperationException("no " + Secret)));
        Assert.Equal($$"""{"Url":"{{Marker}}/x","Id":7}""", policy.Serialize(new { Url = Secret + "/x", Id = 7 }));
        Assert.Equal($$"""{"a":["{{Marker}}"]}""", policy.Format($$"""{"a":["{{Secret.Replace("T", "\\u0054")}}"]}"""));
        Assert.Equal($$"""{"id":"{{Marker}}"}""", policy.Format("""{"id":4111222233}"""));
        Assert.Contains(policy.SerializeProperties([new("Note", "x" + Secret)]), item => item.Value == "x" + Marker);
        var item = policy.Prepare(new SinkEvent("name " + Secret, new Dictionary<string, string> { ["Text"] = Secret, ["Other"] = "1" }))!;
        Assert.Equal(("name " + Marker, Marker, "1"), (item.Name, item.Properties["Text"], item.Properties["Other"]));
        Assert.True(policy.Counts[SecretFingerprints.Detector] >= 8);
    }

    // JSON and addresses can spell each character as an escape, and one can hold the other. Everything around the value stays.
    [Theory]
    [InlineData("""failed {"url":"\u0061bcdefgh","path":"C:\\temp"}""", """failed {"url":"[redacted:secret]","path":"C:\\temp"}""")]
    [InlineData("""sent {"body":"{\"url\":\"x\\u0061bc\\u0064efgh\"}"} twice""", """sent {"body":"{\"url\":\"x[redacted:secret]\"}"} twice""")]
    [InlineData(@"C:\exports\abcdefgh\", @"C:\exports\[redacted:secret]\")]
    [InlineData(@"cut to \u0061bcdefgh", "cut to [redacted:secret]")]
    [InlineData(@"sent {""url"":""https:\/\/host\/?q=%61bcd\u0025%36%35fgh\u0026n=1""} twice", @"sent {""url"":""https:\/\/host\/?q=[redacted:secret]\u0026n=1""} twice")]
    [InlineData("?body=%7B%22q%22%3A%22%5Cu0061bcdefgh%22%7D", "?body=%7B%22q%22%3A%22[redacted:secret]%22%7D")]
    // A form has a plus sign for a space.
    [InlineData("?q=one+two%2Bthree%20four+5", "?q=[redacted:secret]+5")]
    [InlineData(@"C:\exports\", @"C:\exports\")]
    public void AValueIsFoundBehindEscapes(string text, string expected)
    {
        var (policy, run) = Known(null, "abcdefgh", "one two+three four");
        Assert.Equal(expected, policy.Redact(text));
        Assert.Equal(expected, run.Scrub(text));
    }

    // The search reads every escape, also one that belongs to the value or that a backslash before the value makes of its first letter.
    [Theory]
    [InlineData(@"foo\nbar-baz", @"?q=foo\nbar%2Dbaz&n=1", "?q=[redacted:secret]&n=1")]
    [InlineData("ab%41 cdefgh", "?q=ab%41%20cdefgh&n=1", "?q=[redacted:secret]&n=1")]
    [InlineData("ab\"c\\ndefgh", """sent {"p":"ab\"c\ndefgh"} twice""", """sent {"p":"[redacted:secret]"} twice""")]
    [InlineData("p%40ssword1", "ftp://user:p@ssword1@host", "ftp://user:[redacted:secret]@host")]
    [InlineData("nightly key", @"C:\out\nightly%20key.txt", @"C:\out[redacted:secret].txt")]
    // What is left can be too short, or only spaces.
    [InlineData("%41%42%43", "ABC %41%42%43", "ABC [redacted:secret]")]
    [InlineData("%20%20%20%20%20%20%20%20", "a         b", "a         b")]
    public void AValueWithEscapesOfItsOwnIsFound(string secret, string text, string expected)
    {
        var (policy, run) = Known(null, secret);
        Assert.Equal(expected, policy.Redact(text));
        Assert.Equal(expected, run.Scrub(text));
    }

    // Every level of escapes can hide another one. The text is shorter than the value, so only the levels take time.
    [Fact]
    public void TheTimeEndsInsideManyLevelsOfEscapes()
    {
        var (policy, _) = Known(null, new string('s', 5000));
        long now = 0;
        policy.Clock = () => now += System.Diagnostics.Stopwatch.Frequency / 100;
        Assert.Equal(ValueRedaction.RedactedValue, policy.Redact('\\' + string.Concat(Enumerable.Repeat("u005c", 500))));
    }

    // The rules for names would change a part of such a value, and nothing would recognize the rest.
    [Theory]
    [InlineData("mask")]
    [InlineData("drop")]
    public void AValueThatIsAJsonTextLeavesNoPart(string mode)
    {
        const string json = """{"password":"synthetic-pass","note":"vault-canary-value"}""";
        var (policy, _) = Known($$"""{"id":"j","mode":"{{mode}}"}""", json);
        foreach (var (text, masked, dropped) in new[]
        {
            (json, Marker, null), ($$"""{"reply":{{json}},"status":200}""", Marker, null),
            // Here it is only one value of the text.
            (JsonSerializer.Serialize(json), $"\"{Marker}\"", "null"), (JsonSerializer.Serialize(new { reply = json }), $$"""{"reply":"{{Marker}}"}""", """{"reply":null}""")
        })
        {
            Assert.Equal(mode == "mask" ? masked : dropped, policy.Redact(text));
            Assert.Equal(mode == "mask" ? masked : null, policy.RedactEventName(text));
        }
        using var document = JsonDocument.Parse(json);
        foreach (var value in new object[] { document.RootElement, new { Reply = json }, new Dictionary<string, int> { [json] = 1 }, new InvalidOperationException(json) })
            Assert.DoesNotContain("canary", policy.Serialize(value));
        // The same names in another text are no secret.
        Assert.Contains("other", policy.Format("""{"password":"x","note":"other"}"""));
    }

    // A secret can be a part of a JSON text and reach over several fields. A quote inside one field has a backslash.
    [Fact]
    public void AValueThatIsAPartOfAJsonTextLeavesNoPart()
    {
        const string json = """{"password":"synthetic-pass","note":"vault-canary-value","count":1}""";
        var (policy, _) = Known(null, """synthetic-pass","note":"vault-canary-value""", Special);
        Assert.Equal(Marker, policy.Redact(json));
        Assert.Equal(JsonSerializer.Serialize(new { reply = Marker, count = 1 }), policy.Redact(JsonSerializer.Serialize(new { reply = json, count = 1 })));
        Assert.Equal(JsonSerializer.Serialize(new { reply = Marker, count = 1 }), policy.Redact(JsonSerializer.Serialize(new { reply = Special, count = 1 })));
    }

    // Numbers have no quotes. Inside one value, and in a text that is no JSON, only the secret itself has to go.
    [Theory]
    [InlineData("\"one two\"", """{"note":"one two","password":"x"}""", "[redacted:secret]")]
    [InlineData("12345678, 98765432", """[12345678, 98765432, {"password":"x"}]""", "[redacted:secret]")]
    [InlineData("12345678, 98765432", """[/* " */ 12345678, 98765432, {"password":"x"}]""", "[redacted:secret]")]
    [InlineData("12345678, 98765432", """[{"note":"5\" pipe","password":"x"},12345678, 98765432]""", "[redacted:secret]")]
    [InlineData("12345678\n", "[{\"password\":\"x\"},\n12345678\n]", "[redacted:secret]")]
    [InlineData("{a: 1, 2, 3}", """{"url":"/{a: 1, 2, 3}/","count":1}""", """{"url":"/[redacted:secret]/","count":1}""")]
    [InlineData("one, two", "[12/26 10:30] sent one, two", "[12/26 10:30] sent [redacted:secret]")]
    public void OnlyAValueOverSeveralPartsOfAJsonTextHidesAllOfIt(string secret, string text, string expected) =>
        Assert.Equal(expected, Known(null, secret).Policy.Redact(text));

    [Fact]
    public void AValueIsMaskedBeforeTheTextIsCut()
    {
        var run = Settings(new() { [SuperExtensionsSettingKeys.MaxValueLength] = "20" });
        run.Secrets.Add(Secret);
        string text = ValueRedaction.FromSettings(run).Format("0123456789012" + Secret + " and more");
        Assert.DoesNotContain(Secret[..4], text);
    }

    [Fact]
    public void DropModeDropsTheField()
    {
        var (drop, _) = Known("""{"id":"d","mode":"drop"}""", Secret);
        Assert.Null(drop.Redact("a " + Secret));
        Assert.Equal("a", drop.Redact("a"));
    }

    [Fact]
    public void ATextThatCannotBeCheckedInTimeIsWithheld()
    {
        var (policy, _) = Known(null, Secret);
        long now = 0;
        policy.Clock = () => now += System.Diagnostics.Stopwatch.Frequency * 2;
        Assert.Equal(ValueRedaction.RedactedValue, policy.Redact(new string('a', 100)));
        Assert.Equal(1, policy.Counts["limit"]);
    }

    // Many values can have the same length. The time also ends inside the search for one length.
    [Fact]
    public void TheTimeEndsInsideOneLongText()
    {
        var (policy, _) = Known(null, Secret);
        long now = 0;
        policy.Clock = () => now += System.Diagnostics.Stopwatch.Frequency / 100;
        Assert.Equal("short", policy.Redact("short"));
        Assert.Equal(ValueRedaction.RedactedValue, policy.Redact(new string('a', 900_000)));
        Assert.Equal(1, policy.Counts["limit"]);
    }

    // A known value can be a part of a token. The rest of the token is as secret as before.
    [Fact]
    public void ADetectorSeesTheTextBeforeItIsMasked()
    {
        string rest = new('Z', 28), token = "ghp_abcdefgh" + rest;
        var (policy, _) = Known(null, "abcdefgh");
        Assert.Equal($"a {Marker} b", policy.Redact($"a {token} b"));
        Assert.Equal((1L, 1L), (policy.Counts[SecretFingerprints.Detector], policy.Counts.Single(item => item.Key != SecretFingerprints.Detector).Value));
        string other = "ghp_" + new string('Y', 36), both = policy.Redact($"{other} abcdefgh")!;
        Assert.EndsWith(" " + Marker, both);
        Assert.DoesNotContain("YYYYY", both);
    }

    private static (ValueRedaction Policy, RunConfiguration Run) WithKey(params string[] secrets)
    {
        var run = Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"h","mode":"hmac","patterns":["order-[0-9]+"]}""",
            [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Key"
        }, provider: new KeyAsset());
        var policy = ValueRedaction.FromSettings(run);
        foreach (var secret in secrets) run.Secrets.Add(secret);
        return (policy, run);
    }

    private sealed class KeyAsset : IConfigurationAssetProvider
    {
        public string? GetValue(string name) => Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
    }

    [Fact]
    public void AFilteredTextIsCheckedAgainForANewerSecret()
    {
        var (policy, run) = WithKey("first-secret");
        string first = policy.Redact($"order-12 first-secret {Secret}")!;
        Assert.Contains($"] {Marker} {Secret}", first);
        Assert.Same(first, policy.Redact(first));
        string json = policy.Redact($$"""{"a":"first-secret","b":"{{Special.Replace("\"", "\\\"")}}","c":"order-12"}""")!;
        string record = policy.PrepareRecord("""{"order-12":7}""");

        run.Secrets.Add(Secret);
        run.Secrets.Add(Special);
        var item = policy.Prepare(new SinkEvent("late", new Dictionary<string, string> { ["Text"] = first, ["Json"] = json, ["Record"] = record }))!;
        Assert.Equal(first.Replace(Secret, Marker), item.Properties["Text"]);
        using var parsed = JsonDocument.Parse(item.Properties["Json"]);
        Assert.Equal((Marker, Marker), (parsed.RootElement.GetProperty("a").GetString(), parsed.RootElement.GetProperty("b").GetString()));
        Assert.StartsWith("[hmac:", parsed.RootElement.GetProperty("c").GetString());
        // It repeats no secret, so nothing in it changes.
        Assert.Same(record, item.Properties["Record"]);
    }

    // The limit can leave the beginning of a value that nobody knew then.
    [Theory]
    [InlineData("mask", ValueRedaction.RedactedValue)]
    [InlineData("drop", null)]
    public void ATextThatWasCutBeforeASecretWasKnownIsWithheld(string mode, string? expected)
    {
        var (policy, run) = Known($$"""{"id":"c","mode":"{{mode}}"}""", "first-secret");
        string text = new string('a', ValueRedaction.DefaultMaxLength - 5) + Secret;
        string cut = policy.Format(text), json = policy.Serialize(new { Url = text[8..] });
        Assert.All(new[] { cut, json }, item => Assert.Contains("a" + Secret[..5] + "...[truncated", item));
        Assert.Equal((cut, json), (policy.Redact(cut), policy.Redact(json)));
        run.Secrets.Add("another-secret");
        Assert.Equal((expected, expected), (policy.Redact(cut), policy.Redact(json)));
    }

    [Fact]
    public void AValueThatRepeatsASecretHasNoFingerprint()
    {
        var (policy, _) = WithKey("abcdefgh");
        Assert.NotNull(policy.FingerprintValue(@"C:\exports\"));
        Assert.NotNull(policy.FingerprintValue("""{"url":"other","path":"C:\\temp"}"""));
        Assert.Null(policy.FingerprintValue("x abcdefgh"));
        Assert.Null(policy.FingerprintValue("""{"url":"\u0061bcdefgh"}"""));
        string inner = """{"url":"\u0061bcdefgh"}""";
        Assert.Null(policy.FingerprintValue(JsonSerializer.Serialize(new { body = inner })));

        // A text over the limit is not searched at all. Each search reads the clock.
        policy.Clock = () => throw new InvalidOperationException();
        Assert.Null(policy.FingerprintValue(new string('a', SecretFingerprints.MaxTextLength + 1)));
        long now = 0;
        policy.Clock = () => now += System.Diagnostics.Stopwatch.Frequency * 2;
        Assert.Null(policy.FingerprintValue("some other text"));
    }

    [Fact]
    public void ADiagnosticThatIsTooLongIsWithheld() =>
        Assert.Equal(ValueRedaction.RedactedValue, Known(null, Secret).Run.Scrub(new string('a', SecretFingerprints.MaxTextLength + 1)));

    [Fact]
    public void DiagnosticsMaskTheValueAndKeepTheRest()
    {
        var (_, run) = Known(null, Secret);
        Assert.Equal($"Could not open {Marker}.", run.Scrub($"Could not open {Secret}."));
        Assert.Equal("nothing", run.Scrub("nothing"));
    }

    [Fact]
    public void ACredentialOfTheSettingsIsMaskedToo()
    {
        var run = new RunConfiguration(environment: name => name == RunConfiguration.Variable("Super.Test.Probe") ? Secret : null, machine: () => new Dictionary<string, string>());
        var policy = ValueRedaction.FromSettings(run);
        Assert.Equal(Secret, policy.Redact(Secret));
        Assert.Equal(Secret, run.ResolveOperatorSecret("Super.Test.Probe"));
        Assert.Equal(Marker, policy.Redact(Secret));
        Assert.Equal(Secret, ValueRedaction.Default.Redact(Secret));
        // A list of headers spells its values in another way than the text of the workflow.
        int known = run.CredentialCount;
        run.Protect("My&key!long");
        run.Protect("My&key");
        Assert.True(run.CredentialCount > known);
        Assert.Equal($"?q={Marker}&r=My%26key", policy.Redact("?q=My%26key%21long&r=My%26key"));
    }

    // Texts of a run without secrets take the same path as before. The search must not even allocate.
    [Fact]
    public void ARunWithoutSecretsCostsNoSearch()
    {
        var (policy, run) = Known();
        string text = new('a', 1000);
        policy.Clock = () => 0;
        Assert.False(policy.KnowsSecrets);
        long Allocated()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) if (run.Secrets.Mask(text) != text || run.Secrets.TakeReport() != null) throw new InvalidOperationException();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Allocated();
        Assert.Equal(0, Allocated());
        Assert.Null(typeof(SecretFingerprints).GetField("_key", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(run.Secrets));
        foreach (var record in new[] { policy, ValueRedaction.Default }) Assert.Same(text, record.Redact(text));
    }

    // ---------- in a workflow

    private sealed class ReadVault : CodeActivity
    {
        internal string Value { get; init; } = Secret;
        public InArgument<string> AssetName { get; set; } = new();
        public OutArgument<SecureString> Password { get; set; } = new();
        public OutArgument<string> Text { get; set; } = new();
        public OutArgument<string> Username { get; set; } = new();
        public OutArgument<NetworkCredential> Login { get; set; } = new();

        protected override void Execute(CodeActivityContext context)
        {
            Password.Set(context, SafeCaptureTests.SecureText(Value));
            Text.Set(context, "text-" + Value);
            Username.Set(context, "synthetic-user");
            Login.Set(context, new NetworkCredential("synthetic-user", "login-" + Value));
        }
    }

    private sealed class CallService : CodeActivity
    {
        internal SinkPipeline? Pipeline { get; init; }
        public InArgument<string> Url { get; set; } = new();
        public InArgument<string> Failure { get; set; } = new();

        protected override void Execute(CodeActivityContext context)
        {
            Pipeline?.TryEnqueueExplicit(new SinkEvent("call", new Dictionary<string, string> { ["Address"] = Url.Get(context) }), context);
            if (Failure.Get(context) is { } message) throw new InvalidOperationException(message);
        }
    }

    private sealed class Snapshots : IActivityExtension, IFaultEvidenceConsumer
    {
        internal ValueRedaction? Policy { get; private set; }
        public string Name => "Failure snapshots";
        public bool AppliesTo(Activity activity)
        {
            Policy = RuntimeScope.Dispatcher?.Policy.Redaction;
            return false;
        }
        FaultDetailOptions? IFaultEvidenceConsumer.FaultDetails => new(Messages: true, Stack: false);
    }

    private sealed class Observer : IActivityExtension, IWorkflowEventExtension
    {
        public string Name => "Observer";
        public bool CapturesArguments { get; init; } = true;
        public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
        internal ConcurrentQueue<string> Seen { get; } = new();
        internal string All => string.Join('\n', Seen);
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityStarted(ExtensionExecutionContext context) => Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Add(context);
        public void OnActivityFaulted(ActivityFaultEvent context) => Seen.Enqueue(context.Exception.Message ?? "none");
        private void Add(ExtensionExecutionContext context)
        {
            Seen.Enqueue(context.Activity.Name);
            foreach (var value in context.Arguments.Values) Seen.Enqueue((string)value!);
        }
    }

    private const string AsCredential = "credential.read", AsSecret = "secret.read", AsAsset = "asset.read";
    private static string Map(string kind) => $$"""{"{{SecurityActivityMap.TypeName(typeof(ReadVault))}}":"{{kind}}"}""";
    private static Dictionary<string, string> Inputs(string kind) => new() { [SecurityActivityMap.SettingKey] = Map(kind) };

    private static Sequence Workflow(ReadVault? read = null, SinkPipeline? pipeline = null, bool fail = false)
    {
        Variable<SecureString> password = new();
        Variable<string> text = new(), user = new();
        Variable<NetworkCredential> login = new();
        read ??= new();
        (read.Password, read.Text, read.Username, read.Login) = (password, text, user, login);
        read.AssetName = "Vault of the finance team";
        return new()
        {
            Variables = { password, text, user, login },
            Activities =
            {
                read,
                new CallService { Url = "Open the Vault of the finance team" },
                new CallService { Pipeline = pipeline, Url = new(context => "https://host/?p=" + new NetworkCredential("", password.Get(context)).Password) },
                new CallService { Url = new(context => "L " + login.Get(context).Password) },
                new CallService
                {
                    Url = new(context => "T " + text.Get(context) + " " + user.Get(context)),
                    Failure = fail ? new(context => "rejected " + new NetworkCredential("", password.Get(context)).Password) : new()
                }
            }
        };
    }

    private static void Run(Activity root, Observer observer, RunConfiguration settings) =>
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], observer.CapturesArguments, settings).Invoke();

    [Theory]
    [InlineData(AsCredential, true)]
    [InlineData(AsSecret, true)]
    [InlineData(AsAsset, false)]
    public void ASecretReadIsMaskedInLaterActivities(string kind, bool textIsSecret)
    {
        var observer = new Observer();
        Run(Workflow(), observer, Settings(Inputs(kind)));
        Assert.Contains("https://host/?p=" + Marker, observer.Seen);
        Assert.Contains("L " + Marker, observer.Seen);
        // A SecureString of an asset read is a secret. So its characters stay out of the plain text too.
        Assert.DoesNotContain(Secret, observer.All);
        string shown = textIsSecret ? Marker : "text-" + Marker;
        Assert.Contains($"T {shown} {(kind == AsSecret ? Marker : "synthetic-user")}", observer.Seen);
        // An input names the secret. It is not one.
        Assert.Contains("Open the Vault of the finance team", observer.Seen);
    }

    [Fact]
    public void ARuleCanMarkOneStep()
    {
        var observer = new Observer();
        Run(Workflow(new() { DisplayName = "Read vault" }), observer, Settings(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Read vault","securityEvent":"secret.read"},{"displayName":"*","arguments":["Url"]}]"""
        }));
        Assert.Contains("https://host/?p=" + Marker, observer.Seen);
        Assert.DoesNotContain(Secret, observer.All);
    }

    // Failure snapshots check a text for the values of settings first. That check leaves the secrets to the policy.
    [Theory]
    [InlineData("mask")]
    [InlineData("drop")]
    public void FailureSnapshotsKeepTheModeOfThePolicy(string mode)
    {
        Observer observer = new();
        Snapshots snapshots = new();
        var run = Settings(new(Inputs(AsCredential)) { [SuperExtensionsSettingKeys.RedactionPolicy] = $$"""{"id":"d","mode":"{{mode}}"}""" });
        var root = Workflow();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer, snapshots], true, run).Invoke();
        Assert.Equal(mode == "mask", observer.Seen.Contains("https://host/?p=" + Marker));
        Assert.Contains("Open the Vault of the finance team", observer.Seen);
        Assert.DoesNotContain(Secret, observer.All);
        Assert.True(snapshots.Policy!.Counts[SecretFingerprints.Detector] >= 3);
    }

    // The packages of these activities are not in the map of the security events.
    [Theory]
    [InlineData("Super.Http.Activities.GetOAuthToken", "asset.read")]
    [InlineData("Super.Http.Activities.CreateJwt", "asset.read")]
    [InlineData("Super.Config.Activities.GetConfigValue", "asset.read")]
    [InlineData("Super.Http.Activities.ClearTokenCache", null)]
    public void ActivitiesOfSuperThatReturnASecretAreKnown(string type, string? kind)
    {
        Assert.Equal(kind, SecurityActivityMap.Default.SecretKind(type, null));
        Assert.Null(SecurityActivityMap.Default.Classify(type));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a map")]
    public void AnUnknownActivityIsNoSecretRead(string? map)
    {
        var observer = new Observer();
        Run(Workflow(), observer, Settings(map == null ? null : new() { [SecurityActivityMap.SettingKey] = map }));
        Assert.Contains("https://host/?p=" + Secret, observer.Seen);
    }

    [Fact]
    public void DirectEventsExceptionsAndLaterRunsAreCovered()
    {
        var sink = new Sink();
        using var pipeline = new SinkPipeline(sink, new SinkOptions { DiagnosticName = "SecretMasking" });
        var observer = new Observer { CapturesArguments = false };
        var root = Workflow(pipeline: pipeline, fail: true);
        for (int i = 0; i < 2; i++)
            Assert.Throws<InvalidOperationException>(() => Run(root, observer, Settings(Inputs(AsCredential))));
        Assert.Equal(2, observer.Seen.Count(text => text == "rejected " + Marker));
        Assert.True(pipeline.Flush());
        Assert.Equal(["https://host/?p=" + Marker, "https://host/?p=" + Marker], sink.Events.Select(item => item.Properties["Address"]));
    }

    // By default an event waits for the end of the run. Whoever sent it still finds the instance that the sink receives.
    [Fact]
    public void AnEventThatWaitsIsCheckedAgain()
    {
        using var sender = new Sender();
        string cut = new string('a', ValueRedaction.DefaultMaxLength - 5) + Secret;
        var root = new Sequence
        {
            Activities =
            {
                new CallService { Url = "https://host/?p=" + Secret }, new CallService { Url = "https://host/orders" }, new CallService { Url = cut },
                Workflow(fail: true)
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [sender], true, Settings(Inputs(AsCredential)));
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke());
        Assert.Equal(["https://host/?p=" + Marker, "https://host/orders", ValueRedaction.RedactedValue], sender.Received.Events.Take(3).Select(item => item.Properties["Address"]));
        Assert.Equal(sender.Sent, sender.Received.Events.Count);
        Assert.All(sender.Received.Events, item => Assert.Contains(sender.Prepared, prepared => ReferenceEquals(prepared, item)));
    }

    private sealed class Sender : IActivityExtension, IDisposable
    {
        private readonly SinkPipeline _pipeline;
        internal Sink Received { get; } = new();
        internal List<SinkEvent> Prepared { get; } = [];
        internal int Sent { get; private set; }
        internal Sender() => _pipeline = new(Received, new SinkOptions { DiagnosticName = "SecretSender" });
        public string Name => "Sender";
        public bool CapturesArguments => true;
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            if (context.IsRoot) context.FlushOnCompletion(() => _pipeline.Flush());
            if (!context.Arguments.TryGetValue("Url", out var url)) return;
            _pipeline.Submit(new SinkEvent("call", new Dictionary<string, string> { ["Address"] = (string)url! }), Prepared.Add);
            Sent++;
        }
        public void Dispose() => _pipeline.Dispose();
    }

    // An exporter can read its own key while it handles a step. The name of this step was filtered before.
    [Fact]
    public void ASpanIsCheckedAgainForASecretThatItsOwnRecordBrought()
    {
        var spans = new SpanTreeTests.SpanRecorder();
        var root = new Sequence { DisplayName = "Main", Activities = { new CallService { DisplayName = "Use " + Secret }, new CallService { DisplayName = "Next" } } };
        new WorkflowInvoker(root).UseSuperExtensions(root, [new KeyReader(), spans], false, Settings()).Invoke();
        Assert.Equal(["Configuration details withheld.", "Main", "Next"], spans.Spans.Where(span => !span.IsJob).Select(span => span.Name).Order());
    }

    private sealed class KeyReader : IActivityExtension
    {
        public string Name => "Key reader";
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context) => ((RunConfiguration)RuntimeScope.Settings!).Protect(Secret);
    }

    // A handler often reads the password of a mail server before anything reports the exception.
    [Theory]
    [InlineData("rejected " + Secret, "rejected " + Marker)]
    [InlineData("order 12 rejected", "order 12 rejected")]
    public void AMessageIsCheckedAgainAfterItsHandler(string message, string expected)
    {
        var observer = new Observer();
        Run(new TryCatch
        {
            Try = new CallService { Failure = message },
            Catches = { new Catch<InvalidOperationException> { Action = new ActivityAction<InvalidOperationException> { Handler = new ReadVault() } } }
        }, observer, Settings(Inputs(AsCredential)));
        Assert.Contains(expected, observer.Seen);
        Assert.DoesNotContain("none", observer.Seen);
    }

    [Fact]
    public async Task ParallelRunsDoNotShareValues()
    {
        string[] values = ["first-canary-value", "second-canary-value"];
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            string own = values[i % 2], other = values[1 - i % 2];
            var observer = new Observer();
            var root = new Sequence { Activities = { Workflow(new() { Value = own }), new CallService { Url = $"{own} {other}" } } };
            Run(root, observer, Settings(Inputs(AsSecret)));
            Assert.Contains($"{Marker} {other}", observer.Seen);
        })));
    }

    /// <summary>Run below Super Initialize, as on a Robot, and return what the job log shows.</summary>
    private static string[] RobotLog(string kind, params Activity[] steps)
    {
        var robot = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var host = (RecordingExecutorRuntime)robot;
        host.Settings = new DictionarySettingsReader(new() { [SecurityActivityMap.SettingKey] = Map(kind) });
        var root = new Sequence { Activities = { new SuperInitialize() } };
        foreach (var step in steps) root.Activities.Add(step);
        var observer = new Observer();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], true);
        invoker.Extensions.Add(robot);
        invoker.Invoke();
        Assert.DoesNotContain(Secret, observer.All);
        return [.. host.Messages];
    }

    [Fact]
    public void AWarningNamesThePlaceOnceAndNeverTheValue()
    {
        var messages = RobotLog(AsCredential, Workflow());
        var warnings = messages.Where(message => message.EndsWith("[SUPER-D053]")).ToArray();
        Assert.Contains(warnings, message => message.Contains("argument Url of activity") && message.Contains(typeof(CallService).FullName!));
        Assert.Equal(warnings.Length, warnings.Distinct().Count());
        Assert.InRange(warnings.Length, 1, 3);
        Assert.DoesNotContain(Secret, string.Join('\n', messages));
    }

    [Fact]
    public void AMapThatCannotBeReadIsReportedOnce()
    {
        const string type = "UiPath.Core.Activities.GetSecret";
        string valid = $$"""{"{{type}}":"secret.read"}""", typo = $$"""{"{{type}}":"secret.read","My.Vault.GetPin":"secrets.read"}""";
        Assert.DoesNotContain(MapLog(valid), message => message.EndsWith("[SUPER-D055]"));
        foreach (var map in new[] { typo, "asset:Missing" })
        {
            var warning = Assert.Single(MapLog(map), message => message.EndsWith("[SUPER-D055]"));
            Assert.Contains(SecurityActivityMap.SettingKey, warning);
            Assert.DoesNotContain("GetPin", warning);
        }

        static IEnumerable<string> MapLog(string map)
        {
            var robot = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var host = (RecordingExecutorRuntime)robot;
            host.Settings = new DictionarySettingsReader(new() { [SecurityActivityMap.SettingKey] = map });
            var root = new Sequence { Activities = { new SuperInitialize(), new CallService(), new CallService() } };
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new Observer()], true);
            invoker.Extensions.Add(robot);
            invoker.Invoke();
            return host.Messages;
        }
    }

    [Fact]
    public void AnOverflowIsReportedOnce()
    {
        var steps = Enumerable.Range(0, SecretFingerprints.MaxValues / 3 + 3).Select(i => new ReadVault { Value = $"value number {i}" });
        Assert.Single(RobotLog(AsSecret, [.. steps]), message => message.EndsWith("[SUPER-D054]"));
    }

    private sealed class Sink : ISink
    {
        internal ConcurrentQueue<SinkEvent> Events { get; } = new();
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            foreach (var item in batch) Events.Enqueue(item);
            return ValueTask.CompletedTask;
        }
    }
}
#pragma warning restore SUPEREXP001
