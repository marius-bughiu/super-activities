using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class RedactionPolicyTests
{
    private const string Policy = SuperExtensionsSettingKeys.RedactionPolicy;
    private const string Key = SuperExtensionsSettingKeys.RedactionHmacKey;
    private const string Address = "buyer@example.org";
    private const string Card = "4111111111111111";
    private const string Masked = "411111******1111";
    private const string Hmac = """{"id":"orders-v2","mode":"hmac","patterns":["[0-9]+"]}""";
    private static readonly byte[] Sample = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly string Encoded = Convert.ToBase64String(Sample);

    private sealed class Asset(string value) : IConfigurationAssetProvider
    {
        public int Calls;
        public string? GetValue(string name) { Calls++; return name == "Billing" ? value : null; }
    }

    private static ValueRedaction Create(string policy, string? credential = null) =>
        ValueRedaction.FromSettings(new RunConfiguration(new DictionarySettingsReader(new()
        {
            [Policy] = policy, [Key] = "asset:Billing"
        }), provider: credential == null ? null : new Asset(credential)));

    [Fact]
    public void ACutKeepsReplacementsWholeAndRemembersTheLength()
    {
        // The replacement starts inside the limit of 20 characters and ends after it.
        var redaction = ValueRedaction.FromSettings(new RunConfiguration(inputs: new()
        {
            [Policy] = """{"patterns":["SECRET"]}""",
            [SuperExtensionsSettingKeys.MaxValueLength] = "20",
        }));
        var cut = redaction.Format("0123456789 SECRET and more text");
        Assert.Equal("0123456789 ...[truncated, 35 chars]", cut);
        Assert.Equal("0123456789 [redacted] and more text".Length, ValueRedaction.OriginalLength(cut));
        // The limit is right after the brackets of the array type.
        Assert.Equal("abcd...[truncated, 26 chars]", new ValueRedaction([], [], 20).Format("abcd[redacted:Byte[]] more"));
        Assert.Equal("abc[redacted:Byte[]]...[truncated, 25 chars]", new ValueRedaction([], [], 20).Format("abc[redacted:Byte[]] more"));
        // Text that only looks like a cut value, or that is short enough, has no other length.
        Assert.Null(ValueRedaction.OriginalLength("0123...[truncated, 99 chars]"));
        Assert.Null(ValueRedaction.OriginalLength(redaction.Format("short")));
    }

    [Fact]
    public void DetectBeforeTruncationAndOnDecodedJsonInsideNamesAndValues()
    {
        var policy = new ValueRedaction(maxLength: 10);
        Assert.StartsWith("411111****", policy.Format(Card));
        Assert.False(policy.Counts.ContainsKey("email"));
        var text = ValueRedaction.Default.Serialize("""
            {"id":4111111111111111,"who":"buyer\u0040example.org","nested":"{\"ref\":\"buyer@example.org\"}",
             "{\"password\":\"private-text\",\"ref\":\"buyer@example.org\"}":"private-value"}
            """);
        using var data = JsonDocument.Parse(text);
        Assert.Equal(Masked, data.RootElement.GetProperty("id").GetString());
        Assert.Equal("[redacted]", data.RootElement.GetProperty("who").GetString());
        Assert.DoesNotContain("private-", text);
        Assert.DoesNotContain("buyer", text);
        Assert.DoesNotContain(Card, text);
        Assert.Empty(ValueRedaction.Default.Counts);
    }

    // A search in one of these texts always takes its whole 50 ms.
    private const string Slow = """{"id":"slow-v1","mode":"mask","patterns":["^(a+)+$"]}""";
    private static readonly string SlowText = new string('a', 27) + "!";

    [Fact]
    public void AllSearchesOfAValueShareOneSecond()
    {
        var policy = Create(Slow);
        string[] texts = [.. Enumerable.Repeat(SlowText, 40), "harmless"];
        string json = JsonSerializer.Serialize(texts), withheld = JsonSerializer.Serialize(Enumerable.Repeat("[redacted]", texts.Length));
        Assert.Equal(withheld, policy.Serialize(texts));
        Assert.Equal(withheld, policy.Format(json));
        Assert.Equal(withheld, policy.Redact(json));
        // The next value has a second of its own.
        Assert.Equal("harmless", policy.Redact("harmless"));
        Assert.Equal("""["[redacted]","harmless"]""", policy.Serialize(texts[^2..]));
    }

    // Super searches a JSON text part by part and then as a whole. A name goes through several checks on top. None of them
    // has a time of its own. Each search takes one second of the clock here.
    [Theory]
    [InlineData("mask", "text", 2)]
    [InlineData("mask", "value", 2)]
    [InlineData("mask", "object", 2)]
    [InlineData("mask", "exception", 2)]
    [InlineData("mask", "event", 2)]
    [InlineData("drop", "event", 3)]
    [InlineData("mask", "name", 3)]
    [InlineData("drop", "name", 3)]
    [InlineData("mask", "label", 1)]
    public void AllChecksOfAValueOrNameShareItsTime(string mode, string place, int searches)
    {
        var policy = Create(Slow.Replace("mask", mode));
        long now = 0;
        policy.Clock = () => now += System.Diagnostics.Stopwatch.Frequency;
        const string Json = """["harmless"]""";
        bool IsKept() => place switch
        {
            "text" => policy.Redact(Json) == Json,
            "value" => policy.TryWrite(Json) == Json,
            "object" => policy.TryWrite(new[] { "harmless" }, serializeObjects: true) == Json,
            "exception" => policy.TryWrite(new InvalidOperationException(Json))?.EndsWith(Json) == true,
            "event" => policy.RedactEventName(Json) == Json,
            "name" => !policy.ExcludeName(Json),
            _ => !policy.PairWithholdsValue(new Dictionary<string, object?> { ["Name"] = Json, ["Value"] = "harmless" }),
        };
        policy.SearchLimit = TimeSpan.FromSeconds(searches);
        Assert.True(IsKept());
        // The next value or name begins with the whole time again.
        Assert.True(IsKept());
        policy.SearchLimit = TimeSpan.FromSeconds(searches - 1);
        Assert.False(IsKept());
    }

    [Fact]
    public void ManyMatchesInOneTextHaveTheSameLimit()
    {
        var policy = Create(Slow.Replace("^(a+)+$", "(a+)+b|x"));
        string text = string.Concat(Enumerable.Repeat(new string('a', 12) + "!x ", 250));
        // It is fast, but a busy machine can need more than the second.
        policy.SearchLimit = TimeSpan.FromMinutes(1);
        Assert.Equal(text.Replace("x", "[redacted]"), policy.Redact(text));
        policy.SearchLimit = TimeSpan.FromMilliseconds(5);
        Assert.Equal("[redacted]", policy.Redact(text));
    }

    // Super also reads names and keys that contain JSON, and the label of a value.
    [Theory]
    [InlineData("event")]
    [InlineData("name")]
    [InlineData("label")]
    [InlineData("keys")]
    public void AlsoTheSearchesOfANameEndAfterASecond(string place)
    {
        var policy = Create(Slow.Replace("mask", "drop"));
        // Super does not read a label or keys that are much longer than this.
        string json = JsonSerializer.Serialize(Enumerable.Repeat(SlowText, 150));
        var keys = Enumerable.Range(0, 150).ToDictionary(i => $"[{i},\"{SlowText}\"]");
        // Super reads the clock before and after each search.
        int reads = 0;
        policy.Clock = () =>
        {
            reads++;
            return System.Diagnostics.Stopwatch.GetTimestamp();
        };
        if (place == "event") Assert.Null(policy.RedactEventName(json));
        else if (place == "name") Assert.True(policy.ExcludeName(json));
        else if (place == "keys") Assert.DoesNotContain("aaa", policy.Serialize(keys));
        else Assert.True(policy.PairWithholdsValue(new Dictionary<string, object?> { ["Name"] = json, ["Value"] = "harmless" }));
        // A search in one of the 150 texts takes 50 ms, so about 20 of them fit into the second. A key has a number too.
        Assert.InRange(reads / 2, 1, 75);
    }

    [Fact]
    public void TheTimeOfAGetterDoesNotCount()
    {
        string text = Create(Slow).Serialize(new SlowOrder());
        Assert.Contains("first", text);
        Assert.Contains("harmless", text);
    }

    // Reading a value can run code of the workflow, and that code can format another value.
    [Fact]
    public void AValueInsideAnotherOneHasNoTimeOfItsOwn()
    {
        var policy = Create(Slow);
        Assert.DoesNotContain("harmless", policy.Serialize(new Outer(policy, 40)));
        // It does not end the time of the outer one either.
        Assert.Equal("""{"First":"first","Texts":[],"Last":"harmless"}""", policy.Serialize(new Outer(policy, 0)));
    }

    private sealed class Outer(ValueRedaction policy, int texts)
    {
        public string First => policy.Format("first");
        public string[] Texts => [.. Enumerable.Repeat(SlowText, texts)];
        public string Last => "harmless";
    }

    private sealed class SlowOrder
    {
        public string First
        {
            get
            {
                Thread.Sleep(1_500);
                return "first";
            }
        }
        public string Second => "harmless";
    }

    [Fact]
    public void FormattingPreparedJsonAndNestedNewtonsoftValuesKeepsTheOriginalToken()
    {
        var policy = Create(Hmac, Encoded);
        var expected = Create(Hmac, Encoded).Redact(Address);
        var prepared = policy.Serialize(new { Contact = Address });
        Assert.Same(prepared, policy.Format(prepared));
        using var outer = JsonDocument.Parse(policy.Serialize(new { Prepared = prepared,
            Row = new Newtonsoft.Json.Linq.JObject { ["Contact"] = Address } }));
        foreach (var member in outer.RootElement.EnumerateObject())
        {
            using var inner = JsonDocument.Parse(member.Value.GetString()!);
            Assert.Equal(expected, inner.RootElement.GetProperty("Contact").GetString());
        }
        Assert.Equal(2, policy.Counts["email"]);
        Assert.DoesNotContain("regex-1", policy.Counts.Keys);
    }

    [Fact]
    public void ExceptionWithJsonMessageUsesOneTokenPerMatchEvenInsideAnObject()
    {
        var policy = Create(Hmac, Encoded);
        var error = new InvalidOperationException("""{"contact":"buyer@example.org"}""");
        string expected = "System.InvalidOperationException: " + policy.Format(error.Message);
        Assert.Equal(expected, policy.Format(error));
        using var outer = JsonDocument.Parse(policy.Serialize(new { Fault = error }));
        Assert.Equal(expected, outer.RootElement.GetProperty("Fault").GetString());
        Assert.Equal(3, policy.Counts["email"]);
        Assert.DoesNotContain("regex-1", policy.Counts.Keys);
    }

    [Fact]
    public void DropRejectsTheWholeEventNameButOnlyTheMatchingJsonPropertyLeaf()
    {
        var policy = Create("""{"mode":"drop"}""");
        const string data = """["buyer@example.org"]""";
        Assert.Null(policy.Prepare(new SinkEvent(data)));
        Assert.Null(policy.Prepare(new SinkEvent("""{"who":"buyer\u0040example.org"}""")));
        Assert.NotNull(policy.Prepare(new SinkEvent("""["\u006fK"]""")));
        var item = new SinkEvent("Buy", new Dictionary<string, string> { ["Details"] = data });
        Assert.Equal("[null]", policy.Prepare(item)!.Properties["Details"]);
    }

    [Fact]
    public void TokenExpansionNeverExceedsTheTableBudget()
    {
        var policy = Create(Hmac, Encoded);
        using var table = new System.Data.DataTable();
        for (int i = 0; i < 32; i++) table.Columns.Add($"Item{i}");
        Assert.Equal("[truncated]", policy.Format(table));
    }

    [Fact]
    public void KeyedOutputUsesTheMatchedUtf8TextAndIsStableThroughQueueAdmission()
    {
        string expected = "[hmac:" + Convert.ToHexString(
            HMACSHA256.HashData(Sample, Encoding.UTF8.GetBytes(Address))).ToLowerInvariant() + "]";
        var policy = Create(Hmac, Encoded);
        IRedactionPolicy contract = policy;
        var token = Assert.IsType<string>(contract.Redact(Address));
        Assert.Equal(expected, token);
        Assert.Equal(token, Create(Hmac, Encoded).Redact(Address));
        Assert.NotEqual(token, Create(Hmac, Convert.ToBase64String(new byte[32])).Redact(Address));
        Assert.Same(token, policy.Redact(token));
        var json = policy.Serialize(new { Contact = Address });
        var item = new SinkEvent(token, new Dictionary<string, string> { ["Contact"] = json });
        Assert.Same(item, policy.Prepare(item));
        Assert.Same(item, ValueRedaction.Default.Prepare(item));
        Assert.Equal(expected, JsonDocument.Parse(json).RootElement.GetProperty("Contact").GetString());
        Assert.Equal(2, contract.Counts["email"]);
        // A look-alike from the caller has none of the provenance of a prepared result.
        Assert.NotEqual(token, policy.Redact(new string(token.ToCharArray())));
        Assert.DoesNotContain(Card, policy.Redact("[hmac:" + Card + "]"));
        Assert.NotEqual(token, Create(Hmac, Encoded).Redact(token));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("""{"id":"billing\nprivate"}""")]
    [InlineData("""{"mode":"allow"}""")]
    [InlineData("""{"allowListOnly":"true"}""")]
    [InlineData("""{"mode":"mask","mode":"drop"}""")]
    [InlineData("""{"patterns":["private("]}""")]
    [InlineData("""{"properties":["a","a"]}""")]
    [InlineData("""{"properties":[""]}""")]
    [InlineData("""{"unknown":true}""")]
    public void InvalidPoliciesBlockEveryEventAndNeverEchoInput(string json)
    {
        Assert.NotEmpty(RedactionSettings.Validate(json));
        Assert.DoesNotContain("private", RedactionSettings.Validate(json));
        var run = new RunConfiguration(inputs: new() { [Policy] = json });
        var policy = ValueRedaction.FromSettings(run);
        Assert.True(run.Failed);
        Assert.True(policy.AllowListOnly);
        Assert.Null(policy.Redact("safe"));
        Assert.Null(policy.Prepare(new SinkEvent("safe")));
        Assert.Equal(ValueRedaction.RedactedValue, policy.Serialize("plain"));
        Assert.DoesNotContain("private", Assert.Throws<ConfigurationFailure>(run.EnsureValid).Message);
    }

    [Fact]
    public void PolicyMayComeFromAnAssetAndIsBoundOnce()
    {
        Assert.Empty(RedactionSettings.Validate("  "));
        Assert.Empty(RedactionSettings.Validate("asset:Billing"));
        Assert.Empty(RedactionSettings.Validate(Hmac));
        Assert.NotEmpty(RedactionSettings.Validate("asset: "));
        Assert.NotEmpty(RedactionSettings.Validate(new string(' ', 16384) + "{}"));
        var asset = new Asset("""{"id":"sample-v1","patterns":["ORDER-[0-9]+"]}""");
        var run = new RunConfiguration(inputs: new() { [Policy] = "asset:Billing" }, provider: asset);
        var policy = ValueRedaction.FromSettings(run);
        Assert.Equal("sample-v1", policy.Id);
        Assert.Equal("Paid [redacted]", policy.Redact("Paid ORDER-123"));
        Assert.Equal(1, policy.Counts["regex-1"]);
        Assert.Same(policy, CapturePolicy.Create(run, null).Redaction);
        Assert.Equal(1, asset.Calls);
    }

    [Theory]
    [InlineData("environment")]
    [InlineData("input")]
    [InlineData("machine")]
    [InlineData("project")]
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("malformed")]
    public void HmacRequiresACredentialAssetWithExactly32Bytes(string kind)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var reference = kind is "short" or "missing" or "malformed";
        var project = new DictionarySettingsReader(new() { [Policy] = Hmac, [Key] = reference ? "asset:Billing" : Encoded });
        var resolver = new RunConfiguration(project, runtime,
            inputs: kind == "input" ? new() { [Key] = Encoded } : null,
            provider: kind == "short" ? new Asset("YQ==") : kind == "malformed" ? new Asset("private-text") : null,
            environment: name => kind == "environment" && name == "SUPER_EXTENSIONS_REDACTION_HMAC_KEY" ? Encoded : null,
            machine: () => kind == "machine" ? new Dictionary<string, string> { [Key] = Encoded } : new Dictionary<string, string>());
        var policy = ValueRedaction.FromSettings(resolver);
        Assert.Null(policy.Redact(Address));
        Assert.True(resolver.Failed);
        ValueRedaction.Report(resolver);
        Assert.All(((RecordingExecutorRuntime)runtime).Messages, text =>
        {
            Assert.DoesNotContain(Encoded, text);
            Assert.DoesNotContain("private-text", text);
            Assert.DoesNotContain("Billing", text);
        });
    }

    [Fact]
    public void DropModeOmitsScalarFieldsAndKeepsNestedJsonValid()
    {
        var policy = Create("""{"mode":"drop"}""");
        KeyValuePair<string, object?>[] rows = [new("Message", Address), new("Count", 4)];
        Assert.Equal("Count", Assert.Single(policy.SerializeProperties(rows)).Key);
        Assert.Equal("Count", Assert.Single(policy.WriteProperties(rows, policy.Format)).Key);
        Assert.Equal("Count", Assert.Single(policy.WriteProperties(rows, policy.Serialize)).Key);
        Assert.Equal("Count", Assert.Single(policy.WriteProperties(rows, item => item!.ToString()!)).Key);
        Assert.Equal("""{"Contact":null}""", policy.Serialize(new { Contact = Address }));
        Assert.Equal("""[null,1]""", policy.Serialize("""["buyer@example.org",1]"""));
        Assert.Null(policy.Prepare(new SinkEvent(Address)));
        Assert.Throws<ArgumentNullException>(() => policy.Redact(null!));
        Assert.Equal("[redacted]", ValueRedaction.Default.Redact(new string('x', 1_000_001)));
    }

    [Theory]
    [InlineData(true, "[]", false)]
    [InlineData(false, "[]", false)]
    [InlineData(true, """[{"type":"Super.TestFixtures.WriteMessage","displayName":"Send *","arguments":["Message"]}]""", true)]
    [InlineData(true, """[{"displayName":"Elsewhere","arguments":["Message"]}]""", false)]
    public void CaptureIsReadOnlyAndTheActivityIdentityCannotRecoverLiveInputs(bool capture, string rules, bool listed)
    {
        var settings = new DictionarySettingsReader(new()
        {
            [Policy] = """{"allowListOnly":true}""", [SuperExtensionsSettingKeys.ActivityRules] = rules
        });
        var step = new WriteMessage { DisplayName = "Send " + Address, Message = Card };
        var observer = new Observer();
        new WorkflowInvoker(step).UseSuperExtensions(step, [observer], capture, settings).Invoke();
        var context = Assert.Single(observer.Seen);
        Assert.Equal("Send [redacted]", context.Activity.Name);
        Assert.Same(context.Activity, context.Activity);
        Assert.Empty(new ActivityStateRecord(context.WorkflowInstanceId, context.RecordNumber,
            context.Activity, context.State).Arguments);
        var dictionary = Assert.IsAssignableFrom<IDictionary<string, object?>>(context.Arguments);
        Assert.Throws<NotSupportedException>(() => dictionary.Add("Extra", Card));
        if (listed) Assert.Equal(Masked, Assert.Single(context.Arguments).Value);
        else Assert.Empty(context.Arguments);
        if (capture && !listed) Assert.True(context.Redaction.Counts["allow-list"] > 0);
    }

    [Fact]
    public void HostSettingsSurviveAJobWithoutStudioSettingsAndBindTheWorkflowCredentialProvider()
    {
        var settings = new DictionarySettingsReader(new() { [Policy] = Hmac, [Key] = "asset:Billing" });
        var asset = new Asset(Encoded);
        var observer = new Observer();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize { RobotName = Address, TenantName = "North" },
                new WriteMessage { Message = Address }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], true, settings);
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        invoker.Extensions.Add(runtime);
        invoker.Extensions.Add(asset);
        invoker.Invoke();
        var context = Assert.Single(observer.Seen);
        Assert.Equal(1, asset.Calls);
        Assert.Equal("orders-v2", context.Redaction.Id);
        Assert.Equal("North", context.Run.TenantName);
        Assert.Equal(context.Run.RobotName, context.Arguments["Message"]);
        Assert.StartsWith("[hmac:", context.Run.RobotName);
        var log = ((RecordingExecutorRuntime)runtime).Messages;
        Assert.Single(log, line => line.Contains("redaction policy=orders-v2 counts=email="));
        Assert.All(log, line =>
        {
            Assert.DoesNotContain(Address, line);
            Assert.DoesNotContain(Encoded, line);
        });
    }

    [Fact]
    public void LateRobotBindingReplacesTheHostSnapshotWithoutChangingExistingCallbacks()
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.Settings);
        host.Settings = new DictionarySettingsReader(new()
        {
            [Policy] = """{"mode":"drop","patterns":[".+"]}"""
        });
        var observer = new Observer();
        var root = new Sequence
        {
            Activities =
            {
                new WriteMessage { Message = "before" }, new ReadSetting(), new WriteMessage { Message = "after" }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke();
        Assert.Equal(2, observer.Seen.Count);
        var before = observer.Seen[0].Run;
        var after = observer.Seen[1].Run;
        Assert.NotSame(before, after);
        Assert.Equal(before.WorkflowInstanceId, after.WorkflowInstanceId);
        Assert.Equal(before.TraceId, after.TraceId);
        Assert.NotNull(before.MachineName);
        Assert.NotNull(before.UserName);
        Assert.Null(after.MachineName);
        Assert.Null(after.UserName);
    }

    [Fact]
    public void RetryUsesOriginalJobAndLabelsWithoutReusingAnEarlierReplacement()
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation, ExecutorFeatureKeys.Settings);
        host.ProcessName = "Billing processor";
        host.Settings = new DictionarySettingsReader(new()
        {
            [Policy] = """{"patterns":["^Billing .+$"]}""",
            ["Example.Lookup"] = "asset:Missing"
        });
        var inputs = new Dictionary<string, string>
        {
            [Policy] = """{"mode":"drop","patterns":["^Billing .+$","^Purchasing$"]}""",
            ["Missing"] = "fixed"
        };
        var observer = new Observer();
        var read = new ReadSetting();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize { RobotName = "Billing unit", FolderName = "Purchasing" },
                new WriteMessage { Message = "before" }, read,
                new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => inputs) },
                new WriteMessage { Message = "after" }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke();
        Assert.True(read.Failed);
        Assert.Equal(2, observer.Seen.Count);
        var before = observer.Seen[0].Run;
        var after = observer.Seen[1].Run;
        Assert.NotSame(before, after);
        Assert.Equal(before.WorkflowInstanceId, after.WorkflowInstanceId);
        Assert.Equal(before.TraceId, after.TraceId);
        Assert.Equal(host.JobId, after.JobId);
        Assert.Equal("[redacted]", before.RobotName);
        Assert.Equal("[redacted]", before.ProcessName);
        Assert.Equal("Purchasing", before.FolderName);
        Assert.Null(after.RobotName);
        Assert.Null(after.ProcessName);
        Assert.Null(after.FolderName);
    }

    private sealed class ReadSetting : CodeActivity
    {
        internal bool Failed { get; private set; }
        protected override void Execute(CodeActivityContext context)
        {
            try { SuperExtensions.ConfigurationForRun(context).Resolve("Example.Lookup"); }
            catch (ConfigurationFailure) { Failed = true; }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingKeyPreventsAttachmentAndCallbacksUnderEitherFailureMode(bool failJob)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        ((RecordingExecutorRuntime)runtime).Settings = new DictionarySettingsReader(new()
        {
            [Policy] = Hmac, [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = failJob
        });
        var observer = new Observer();
        var root = new Sequence { Activities = { new SuperInitialize(), new WriteMessage { Message = Address } } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], true);
        invoker.Extensions.Add(runtime);
        if (failJob) Assert.Throws<SuperAttachException>(() => invoker.Invoke());
        else invoker.Invoke();
        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Empty(observer.Seen);
    }

    [Fact]
    public void QueueAppliesThePolicyToTheEntireEventBeforeEitherSinkSeesIt()
    {
        var run = new RunConfiguration(inputs: new() { [Policy] = """{"id":"orders"}""" });
        using var scope = new RuntimeScope(null, run);
        var id = Guid.Empty.ToString("D");
        var item = new SinkEvent("Buy " + Card, new Dictionary<string, string>
        {
            ["Details"] = "Charge " + Card, ["Password"] = "hidden", ["Contact"] = Address,
            ["Name"] = "password", ["Value"] = "hidden", [Address] = "hidden",
            ["WorkflowInstanceId"] = id, ["OperationId"] = Guid.Empty.ToString("N")
        }, DateTime.UtcNow);
        for (int i = 0; i < 2; i++)
        {
            var sink = new RecordingSink();
            using var pipeline = new SinkPipeline(sink);
            SinkEvent? prepared = null;
            Assert.Equal(SinkDrainResult.Drained, pipeline.EnqueueAndFlush(item, safe => prepared = safe));
            var safe = Assert.Single(sink.Events);
            Assert.Same(safe, prepared);
            Assert.Equal("Buy " + Masked, safe.Name);
            Assert.Equal(item.EventTime, safe.EventTime);
            Assert.Equal("Charge " + Masked, safe.Properties["Details"]);
            Assert.Equal("[redacted]", safe.Properties["Contact"]);
            Assert.Equal("[redacted]", safe.Properties["Value"]);
            Assert.Equal(id, safe.Properties["WorkflowInstanceId"]);
            Assert.DoesNotContain("hidden", safe.Properties.Values);
            Assert.DoesNotContain(Address, safe.Properties.Keys);
        }
        Assert.Equal("Buy " + Card, item.Name);
        Assert.Equal(4, ValueRedaction.FromSettings(run).Counts["card"]);
    }

    [Fact]
    public void RejectedEventsHaveNoReceiptAndTheNextBindingHasSeparateCounters()
    {
        var sink = new RecordingSink();
        using var pipeline = new SinkPipeline(sink);
        var settings = new RunConfiguration(inputs: new() { [Policy] = """{"mode":"drop"}""" });
        using (new RuntimeScope(null, settings))
        {
            Assert.False(pipeline.TryEnqueue(new SinkEvent(Address)));
            Assert.Equal(SinkDrainResult.Rejected, pipeline.EnqueueAndFlush(new SinkEvent(Address), _ => Assert.Fail()));
            Assert.True(pipeline.TryEnqueue(new SinkEvent("OK", new Dictionary<string, string> { ["Contact"] = Address })));
        }
        using (new RuntimeScope(null, new RunConfiguration()))
        {
            Assert.Equal(SinkDrainResult.Drained, pipeline.EnqueueAndFlush(new SinkEvent(Address)));
        }
        Assert.Equal(2, pipeline.DroppedCount);
        Assert.Empty(sink.Events[0].Properties);
        Assert.Equal("[redacted]", sink.Events[1].Name);
        Assert.Equal(3, ValueRedaction.FromSettings(settings).Counts["email"]);
    }

    // The security forwarder filters each value itself. A project's rules for whole events must not drop its records.
    [Fact]
    public void APreparedEventSkipsTheRulesForWholeEventsButNotAFailedConfiguration()
    {
        var sink = new RecordingSink();
        using var pipeline = new SinkPipeline(sink);
        var item = new SinkEvent("Record for " + Address, new Dictionary<string, string> { ["Password"] = "checked before" });
        using (new RuntimeScope(null, new RunConfiguration(inputs: new() { [Policy] = """{"mode":"drop"}""" })))
        {
            Assert.False(pipeline.TryEnqueueExplicit(item));
            Assert.True(pipeline.TryEnqueuePrepared(item));
            Assert.True(pipeline.Flush());
        }
        Assert.Equal([item], sink.Events);
        Assert.Equal(1, pipeline.DroppedCount);

        var failed = new RunConfiguration(environment: _ => null, machine: () => throw new InvalidOperationException());
        Assert.ThrowsAny<Exception>(() => failed.Resolve(Policy));
        using (new RuntimeScope(null, failed))
        {
            Assert.False(pipeline.TryEnqueuePrepared(item));
        }
        Assert.True(pipeline.Flush());
        Assert.Single(sink.Events);
        Assert.Equal(2, pipeline.DroppedCount);
    }

    private sealed class RecordingSink : ISink
    {
        public readonly List<SinkEvent> Events = [];
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            Events.AddRange(batch);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Observer";
        public List<ExtensionExecutionContext> Seen { get; } = [];
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityClosed(ExtensionExecutionContext context) => Seen.Add(context);
    }
}
#pragma warning restore SUPEREXP001
