using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;
using static Super.Extensions.TelemetryConventions;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class AiCallTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";
    private const string Prompt = "Summarize the complaint of Dana Example, order 7731.", Answer = "Refund the order.";
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly Dictionary<string, string> Keyed = new()
    {
        [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"orders-v2","mode":"hmac"}""",
        [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Join"
    };

    private static AiCall Chat() => new()
    {
        Outcome = AiCallOutcome.Completed, Operation = "chat", Provider = "example", Model = "demo-model", Input = Prompt, Output = Answer
    };

    private static string Hash(string text) =>
        $"[hmac:{Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(text))).ToLowerInvariant()}]";

    private static Dictionary<string, string> With(string key, string value) => new(Keyed) { [key] = value };

    private static string? Text(JsonElement record, string name) => record.TryGetProperty(name, out var value) ? value.ToString() : null;

    /// <summary>Run the step below Main with these settings and return what a sink received and the log.</summary>
    private static (JsonElement[] Records, List<string> Log, Exception? Error) Run(Activity root, Dictionary<string, string>? settings = null,
        params IActivityExtension[] extensions)
    {
        var sink = extensions.OfType<Sink>().LastOrDefault() ?? new Sink();
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        ((RecordingExecutorRuntime)runtime).Settings = new Settings(settings ?? Keyed);
        var main = new Sequence { DisplayName = "Main", Activities = { new SuperInitialize(), root } };
        var invoker = new WorkflowInvoker(main);
        invoker.UseSuperExtensions(main, extensions.Length > 0 ? extensions : [sink], projectSettings: new RunConfiguration(runtime: runtime));
        invoker.Extensions.Add(runtime);
        var error = Record.Exception(() => invoker.Invoke(TimeSpan.FromSeconds(15)));
        return (sink.Records, ((RecordingExecutorRuntime)runtime).Messages, error);
    }

    [Fact]
    public void ACallHasOneAttributedRecordWithoutItsText()
    {
        var step = new CallStep(Chat()) { DisplayName = "Summarize complaint" };
        var results = step.Results;
        var (records, _, error) = Run(new Sequence { DisplayName = "Handle case", Activities = { step } });

        Assert.Null(error);
        Assert.Equal([true], results);
        var record = Assert.Single(records);
        Assert.Equal("ai.call", Text(record, SecurityRecord.Name));
        Assert.Equal("Closed", Text(record, SecurityRecord.Outcome));
        Assert.Equal("completed", Text(record, Ai + "outcome"));
        Assert.Equal(["chat", "example", "demo-model"], new[] { "gen_ai.operation.name", "gen_ai.provider.name", "gen_ai.request.model" }
            .Select(name => Text(record, name)));
        Assert.Equal("Main > Handle case > Summarize complaint", Text(record, SecurityRecord.ActivityPath));
        Assert.Equal("Summarize complaint", Text(record, ActivityDisplayName));
        Assert.Equal(typeof(CallStep).FullName, Text(record, ActivityClrType));
        Assert.Equal(step.Id, Text(record, ActivityId));
        Assert.NotNull(Text(record, ActivityInstanceId));
        Assert.Equal((Hash(Prompt), Hash(Answer)), (Text(record, Ai + "input_hash"), Text(record, Ai + "output_hash")));
        Assert.Equal(("keyed", "orders-v2"), (Text(record, Ai + "hash_state"), Text(record, Ai + "redaction_id")));
        Assert.DoesNotContain("Dana", record.GetRawText());
        Assert.DoesNotContain("Refund", record.GetRawText());
        Assert.DoesNotContain(record.EnumerateObject(), field => field.Name.Contains("usage") || field.Name.Contains("cost") || field.Name.Contains("preview"));
    }

    // Every way a call can end goes through one finally block, as the guide shows it.
    [Theory]
    [InlineData(AiCallOutcome.Completed, "completed", "Closed")]
    [InlineData(AiCallOutcome.Failed, "failed", "Faulted")]
    [InlineData(AiCallOutcome.Unspecified, "failed", "Faulted")]
    [InlineData((AiCallOutcome)99, "failed", "Faulted")]
    [InlineData(AiCallOutcome.Canceled, "canceled", "Canceled")]
    [InlineData(AiCallOutcome.Blocked, "blocked", "Canceled")]
    public void EachOutcomeHasOneRecord(AiCallOutcome outcome, string expected, string envelope)
    {
        var call = Chat();
        call.Outcome = outcome;
        var step = new CallStep(call) { Error = outcome == AiCallOutcome.Completed ? null : new InvalidOperationException("Dana Example") };
        var (records, _, error) = Run(step);
        Assert.Same(step.Error, error);
        var record = Assert.Single(records);
        Assert.Equal((expected, envelope), (Text(record, Ai + "outcome"), Text(record, SecurityRecord.Outcome)));
    }

    [Fact]
    public void ACanceledStepRecordsItsCallOnce()
    {
        var step = new AsyncCallStep();
        var (records, _, error) = Run(new System.Activities.Statements.Parallel
        {
            // The first branch ends the Parallel, which cancels the call that is still waiting.
            CompletionCondition = new System.Activities.Expressions.Literal<bool>(true),
            Branches = { new Delay { Duration = new InArgument<TimeSpan>(_ => TimeSpan.FromMilliseconds(50)) }, step }
        });
        Assert.Null(error);
        Assert.Equal("canceled", Text(Assert.Single(records), Ai + "outcome"));
    }

    [Fact]
    public void ReportingTheSameCallAgainAddsNoRecord()
    {
        var step = new CallStep(Chat()) { Times = 3 };
        Assert.Single(Run(step).Records);
        Assert.Equal([true, true, true], step.Results);

        // A call that no sink accepted can be reported again. It is still the same record.
        var sink = new Sink { Refusals = 1 };
        step = new CallStep(Chat()) { Times = 3 };
        Run(step, null, sink);
        Assert.Equal([false, true, true], step.Results);
        var record = Assert.Single(sink.Records);
        Assert.Equal(Text(JsonSerializer.Deserialize<JsonElement>(Assert.Single(sink.Refused)), SecurityRecord.Prefix + "id"), Text(record, SecurityRecord.Prefix + "id"));
    }

    [Theory]
    [InlineData("Sample.Client+RateLimit`1", true)]
    [InlineData("rate_limit:429", true)]
    [InlineData("-32602", true)]
    [InlineData("Bad request: Dana", false)]
    // A message in many languages has no spaces. Neither does compact JSON.
    [InlineData("顧客「山田太郎」の診断を要約できませんでした。", false)]
    [InlineData("{\"error\":\"Dana\"}", false)]
    [InlineData("https://example.org/patients/7731", false)]
    [InlineData("dana@example.org", false)]
    [InlineData("timeout\n", false)]
    public void AnErrorTypeIsAClassOrACodeAndNeverAMessage(string value, bool kept)
    {
        var record = Assert.Single(Run(new CallStep(new AiCall { Tool = "lookup", ErrorType = value })).Records);
        Assert.Equal(kept ? value : null, Text(record, Ai + "error_type"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"mode":"drop"}""")]
    public void WithoutAKeyTheRecordHasNoHashAndSaysSo(string policy)
    {
        var record = Assert.Single(Run(new CallStep(Chat()), new() { [SuperExtensionsSettingKeys.RedactionPolicy] = policy }).Records);
        Assert.Equal("no_key", Text(record, Ai + "hash_state"));
        Assert.DoesNotContain(record.EnumerateObject(), field => field.Name.EndsWith("_hash") || field.Name.EndsWith("sha256") || field.Name.EndsWith("redaction_id"));
        // Not even the length helps to guess a short answer.
        Assert.DoesNotContain(record.EnumerateObject(), field => field.Name.Contains("length"));
        Assert.DoesNotContain("Dana", record.GetRawText());

        // Super does not attach with an HMAC policy that has no key, so a missing hash never looks like a keyed one.
        var step = new CallStep(Chat());
        Assert.Empty(Run(step, new() { [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"hmac"}""" }).Records);
        Assert.Equal([false], step.Results);

        // Nothing is missing when the caller supplied no text.
        Assert.Null(Text(Assert.Single(Run(new CallStep(new AiCall { Tool = "lookup" })).Records), Ai + "hash_state"));
    }

    [Theory]
    [InlineData("true", true, null)]
    [InlineData("false", false, null)]
    [InlineData("maybe", false, "SUPER-D014")]
    [InlineData("asset:Missing", false, "SUPER-D014")]
    public void PreviewsNeedTheProjectSetting(string value, bool expected, string? code)
    {
        var call = Chat();
        call.Input = "Write to dana@example.org about order 7731.";
        call.Output = new string('a', 255) + "\U0001F600" + new string('b', 100);
        var (records, log, _) = Run(new CallStep(call), With(SuperExtensionsSettingKeys.AiPreviews, value));
        var record = Assert.Single(records);
        Assert.Equal(expected, Text(record, Ai + "input_preview") != null);
        Assert.Equal(expected, Text(record, Ai + "output_preview") != null);
        Assert.Equal(code != null, log.Any(line => line.Contains("SUPER-D014")));
        Assert.DoesNotContain("dana@", record.GetRawText());
        if (!expected) return;
        Assert.Equal($"Write to {Hash("dana@example.org")} about order 7731.", Text(record, Ai + "input_preview"));
        Assert.Equal(new string('a', 253) + "...", Text(record, Ai + "output_preview"));
    }

    [Fact]
    public void AnAllowListAndPrivateStepsKeepPreviewsOut()
    {
        string? Preview(string? policy, Activity? root = null)
        {
            var settings = With(SuperExtensionsSettingKeys.AiPreviews, "true");
            if (policy != null) settings[SuperExtensionsSettingKeys.RedactionPolicy] = policy;
            var (records, _, error) = Run(root ?? new CallStep(Chat()), settings);
            Assert.Null(error);
            var record = Assert.Single(records);
            Assert.DoesNotContain("Refund", Text(record, Ai + "input_preview") ?? "");
            return Text(record, Ai + "input_preview");
        }

        Assert.Equal(Prompt, Preview(null));
        Assert.Null(Preview("""{"mode":"hmac","allowListOnly":true}"""));
        Assert.Equal(Prompt, Preview("""{"mode":"hmac","allowListOnly":true,"properties":["AiInput"]}"""));
        // UiPath keeps the values of a step with this name out of its own logs too.
        Assert.Null(Preview(null, new CallStep(Chat()) { DisplayName = "Private: notes" }));
        Assert.Null(Preview(null, new Sequence { DisplayName = "Private: notes", Activities = { new CallStep(Chat()) } }));
    }

    [Fact]
    public void AttributesAreFilteredAndNumbersAreOnlyWhatTheCallerReports()
    {
        var call = new AiCall
        {
            Outcome = AiCallOutcome.Failed, Operation = "execute_tool", ResponseModel = "demo-model-2", ResponseId = "resp-1", ConversationId = "talk-1",
            Agent = "helper", Tool = "lookup", McpMethod = "tools/call", Server = "orders-mcp", InputTokens = 0, OutputTokens = -1,
            Cost = 0.0021m, CostCurrency = "USD", Duration = TimeSpan.FromMilliseconds(12.5), ErrorType = "rate_limit_exceeded",
            Verdict = "allow", Decision = "approved", Approver = "dana@example.org", Model = new string('m', 513), Provider = " ",
            DecisionTime = new DateTimeOffset(2026, 3, 19, 12, 23, 40, TimeSpan.FromHours(1))
        };
        var record = Assert.Single(Run(new CallStep(call)).Records);
        Assert.Equal(
            ["execute_tool", "demo-model-2", "resp-1", "talk-1", "helper", "lookup", "tools/call", "orders-mcp", "0", null, "0.0021", "USD", "12.5",
                "rate_limit_exceeded", "allow", "approved", Hash("dana@example.org"), "2026-03-19T11:23:40.0000000Z", null, null],
            new[]
            {
                "gen_ai.operation.name", "gen_ai.response.model", "gen_ai.response.id", "gen_ai.conversation.id", "gen_ai.agent.name", "gen_ai.tool.name",
                "mcp.method.name", Ai + "server", "gen_ai.usage.input_tokens", "gen_ai.usage.output_tokens", Ai + "cost_amount", Ai + "cost_currency",
                Ai + "duration_ms", Ai + "error_type", Ai + "verdict", Ai + "decision", Ai + "approver", Ai + "decision_time",
                "gen_ai.request.model", "gen_ai.provider.name"
            }.Select(name => Text(record, name)));

        // A currency means nothing without an amount, and the default time is one that nobody set.
        call = new AiCall { Tool = "lookup", CostCurrency = "USD", Cost = -1, Duration = TimeSpan.FromSeconds(-1), DecisionTime = default(DateTimeOffset) };
        record = Assert.Single(Run(new CallStep(call)).Records);
        Assert.DoesNotContain(record.EnumerateObject(), field => field.Name.Contains("cost") || field.Name.Contains("decision") || field.Name.EndsWith("ai.duration_ms"));
    }

    [Fact]
    public void ALongPathKeepsItsInnermostStepsAndLeavesOutHiddenOnes()
    {
        Activity root = new CallStep(Chat()) { DisplayName = "Ask" };
        for (int i = 9; i >= 0; i--) root = new Sequence { DisplayName = $"Level {i} " + new string('x', 60), Activities = { root } };
        string path = Text(Assert.Single(Run(root).Records), SecurityRecord.ActivityPath)!;
        Assert.Equal(512, path.Length);
        Assert.StartsWith("...", path);
        Assert.EndsWith("x > Ask", path);

        var hidden = new Sequence { DisplayName = "Merger", Activities = { new CallStep(Chat()) { DisplayName = "Ask dana@example.org" } } };
        path = Text(Assert.Single(Run(hidden, With(SuperExtensionsSettingKeys.ActivityRules, """[{"displayName":"Merger","level":"Off"}]""")).Records),
            SecurityRecord.ActivityPath)!;
        Assert.Equal("Main > Ask " + Hash("dana@example.org"), path);
    }

    // The record is evidence, so a rule cannot remove it. The name of the step can still be private.
    [Theory]
    [InlineData("Off", null, "Main")]
    [InlineData("Summary", null, "Main")]
    [InlineData("Errors", "Ask Contoso", "Main > Ask Contoso")]
    public void ARuleThatHidesTheStepKeepsTheRecordWithoutItsName(string level, string? name, string path)
    {
        var step = new CallStep(Chat()) { DisplayName = "Ask Contoso" };
        var record = Assert.Single(Run(step, With(SuperExtensionsSettingKeys.ActivityRules,
            $$"""[{"displayName":"Ask Contoso","level":"{{level}}"}]""")).Records);
        Assert.Equal((name, path), (Text(record, ActivityDisplayName), Text(record, SecurityRecord.ActivityPath)));
        Assert.Equal(name != null, record.GetRawText().Contains("Contoso"));
        Assert.EndsWith(nameof(CallStep), Text(record, ActivityClrType));
        Assert.NotNull(Text(record, ActivityInstanceId));
    }

    [Fact]
    public void AForwarderThatRecoversBetweenTwoFailuresStaysInUse()
    {
        var forwarder = new Forwarder(failing: [1, 3, 5]);
        var steps = new Sequence();
        for (int i = 0; i < 6; i++) steps.Activities.Add(new CallStep(Chat()));
        Run(steps, With(SuperExtensionsSettingKeys.FailureThreshold, "2"), forwarder);
        Assert.Equal(6, forwarder.Offers);

        // Two failures in a row still turn it off for the rest of the run.
        forwarder = new Forwarder(failing: [1, 2]);
        steps = new Sequence();
        for (int i = 0; i < 6; i++) steps.Activities.Add(new CallStep(Chat()));
        Run(steps, With(SuperExtensionsSettingKeys.FailureThreshold, "2"), forwarder);
        Assert.Equal(2, forwarder.Offers);
    }

    // The call already happened. Whatever is wrong with its record, the step returns the answer.
    [Fact]
    public void AProblemWithTheRecordNeverReachesTheCall()
    {
        var step = new CallStep(Chat());
        var (_, log, error) = Run(step, null, new Sink { Error = new InvalidOperationException("private") });
        Assert.Null(error);
        Assert.Equal([false], step.Results);
        Assert.Contains(log, line => line.Contains("SUPER-D008"));

        // One broken sink does not keep the record from another one.
        var good = new Sink();
        step = new CallStep(Chat());
        Run(step, null, new BrokenSink { Error = new InvalidOperationException("private") }, good);
        Assert.Equal([true], step.Results);
        Assert.Single(good.Records);
    }

    [Fact]
    public void WithoutSuperOrWhenItIsDisabledTheStepGoesOn()
    {
        SuperExtensions.Clear();
        string[] Messages()
        {
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var alone = new CallStep(Chat());
            var invoker = new WorkflowInvoker(alone);
            invoker.Extensions.Add(runtime);
            invoker.Invoke(TimeSpan.FromSeconds(15));
            Assert.Equal([false], alone.Results);
            return [.. ((RecordingExecutorRuntime)runtime).Messages];
        }
        Assert.Contains(Messages(), line => line.Contains("Super Initialize"));

        var step = new CallStep(Chat());
        Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        try
        {
            Assert.Empty(Run(step).Records);
            Assert.Empty(Messages());
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }
        Assert.Equal([false], step.Results);

        Assert.False(SuperCode.TryRecordAiCall(Chat()));
        Assert.Throws<ArgumentNullException>(() => SuperExtensions.TryRecordAiCall(null!, Chat()));
    }

    [Fact]
    public void CodedWorkflowsRecordACallForTheStepThatMadeIt()
    {
        var sink = new Sink();
        using (var run = CodedRun.Begin("Main", extensions: [sink]))
        {
            Assert.Throws<ArgumentNullException>(() => SuperCode.TryRecordAiCall(null!));
            SuperCode.Step("Handle case", () => SuperCode.Step("Ask", () => Assert.True(SuperCode.TryRecordAiCall(Chat()))));
            Assert.True(run.TryRecordAiCall(new AiCall { Tool = "lookup" }));
            run.Complete();
        }
        Assert.Equal(["Ask", "Main"], sink.Records.Select(record => Text(record, ActivityDisplayName)));
        Assert.EndsWith("Ask", Text(sink.Records[0], SecurityRecord.ActivityPath));
        Assert.Equal("no_key", Text(sink.Records[0], Ai + "hash_state"));
    }

    [Fact]
    public void AnExtensionRecordsACallThatItSaw()
    {
        var sink = new Sink();
        var observer = new Observer();
        Run(new WriteLine { DisplayName = "Call the model" }, null, sink, observer);
        var record = Assert.Single(sink.Records);
        Assert.Equal(("Call the model", "Main > Call the model"), (Text(record, ActivityDisplayName), Text(record, SecurityRecord.ActivityPath)));
        Assert.False(SuperExtensions.TryRecordAiCall(observer.Seen!, Chat()));

        // A host can use one extension for several runs. A context that it kept must not mix two of them.
        sink = new Sink();
        var later = new Observer { Kept = observer.Seen };
        var log = Run(new WriteLine { DisplayName = "Another run" }, null, sink, later).Log;
        Assert.Empty(sink.Records);
        Assert.Contains(log, line => line.Contains("the context of another run"));
    }

    /// <summary>Project settings and the assets behind them, as a Robot supplies both.</summary>
    private sealed class Settings(Dictionary<string, string> values) : IActivitiesSettingsReader, IConfigurationAssetProvider
    {
        public string? GetValue(string name) => name == "Join" ? Convert.ToBase64String(Key) : null;

        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var text) & text is T;
            value = found ? (T)(object)text! : default!;
            return found;
        }
    }

    /// <summary>Makes a call as the guide shows it: one object, reported in a finally block.</summary>
    private sealed class CallStep(AiCall call) : CodeActivity
    {
        internal int Times { get; init; } = 1;
        internal Exception? Error { get; init; }
        internal List<bool> Results { get; } = [];

        protected override void Execute(CodeActivityContext context)
        {
            try { if (Error != null) throw Error; }
            finally { for (int i = 0; i < Times; i++) Results.Add(SuperExtensions.TryRecordAiCall(context, this, call)); }
        }
    }

    private sealed class AsyncCallStep : AsyncCodeActivity
    {
        private readonly CancellationTokenSource _stop = new();

        protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
        {
            var task = new TaskCompletionSource<object?>(state);
            Task.Delay(Timeout.Infinite, _stop.Token).ContinueWith(_ => { task.SetCanceled(); callback(task.Task); }, TaskScheduler.Default);
            return task.Task;
        }

        protected override void Cancel(AsyncCodeActivityContext context) => _stop.Cancel();

        protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
        {
            var call = new AiCall { Provider = "example" };
            try
            {
                ((Task)result).GetAwaiter().GetResult();
                call.Outcome = AiCallOutcome.Completed;
            }
            catch (OperationCanceledException) when (context.IsCancellationRequested)
            {
                call.Outcome = AiCallOutcome.Canceled;
                context.MarkCanceled();
            }
            finally { SuperExtensions.TryRecordAiCall(context, this, call); }
        }
    }

    private sealed class BrokenSink : Sink;

    private class Sink : IActivityExtension, IRunRecordSink
    {
        private readonly List<string> _records = [];
        internal Exception? Error { get; init; }
        internal bool Accepts { get; init; } = true;
        internal int Refusals { get; init; }
        internal List<string> Refused { get; } = [];
        internal JsonElement[] Records => [.. _records.Select(json => JsonSerializer.Deserialize<JsonElement>(json))];
        public string Name => GetType().Name;
        public bool AppliesTo(Activity activity) => false;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }

        public void EnqueueRecord(SinkEvent record) => TryEnqueueRecord(record);

        public bool TryEnqueueRecord(SinkEvent record)
        {
            if (Error != null) throw Error;
            bool accepts = Accepts && Refused.Count >= Refusals;
            (accepts ? _records : Refused).Add(record.Properties["Record"]);
            return accepts;
        }
    }

    /// <summary>Takes records like the security event forwarder, but some offers throw.</summary>
    private sealed class Forwarder(int[] failing) : IActivityExtension, ISecurityRecordSink
    {
        public bool Enabled => true;
        internal int Offers { get; private set; }
        public string Name => nameof(Forwarder);
        public bool AppliesTo(Activity activity) => false;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }

        public bool TryOffer(RunContext run, SecurityRecord record) =>
            failing.Contains(++Offers) ? throw new IOException("The disk is busy.") : false;
    }

    private sealed class Observer : IActivityExtension
    {
        internal ExtensionExecutionContext? Kept { get; init; }
        internal ExtensionExecutionContext? Seen { get; private set; }
        public string Name => nameof(Observer);
        public bool AppliesTo(Activity activity) => activity is WriteLine;
        public void OnActivityStarted(ExtensionExecutionContext context) { }

        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Seen = context;
            Assert.Equal(Kept == null, SuperExtensions.TryRecordAiCall(Kept ?? context, Chat()));
        }
    }
}
