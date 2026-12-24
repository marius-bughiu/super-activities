using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.Audit.Activities.ViewModels;
using Super.Extensions;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class WriteAiAuditRecordTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";

    private static WriteAiAuditRecord Full() => new()
    {
        Outcome = AiCallOutcome.Completed, Operation = "chat", Provider = "example", Model = "demo-model", ResponseModel = "demo-model-2",
        ResponseId = "resp-1", ConversationId = "talk-1", Agent = "helper", Tool = "lookup", Server = "orders", Input = "question", Output = "answer",
        InputTokens = 412L, OutputTokens = 0L, Cost = new InArgument<decimal?>(_ => 0.0021m), CostCurrency = "USD",
        Duration = new InArgument<TimeSpan?>(_ => TimeSpan.FromSeconds(2)), ErrorType = "none", Verdict = "allow", Decision = "approved",
        Approver = "reviewer-01", DecisionTime = new InArgument<DateTime?>(_ => new DateTime(2026, 3, 19, 11, 23, 40, DateTimeKind.Utc))
    };

    private static JsonElement[] Run(WriteAiAuditRecord activity, Sink? sink = null, List<bool>? accepted = null)
    {
        sink ??= new Sink();
        var result = new Variable<bool>();
        activity.Accepted = result;
        var root = new Sequence
        {
            Variables = { result },
            Activities = { new SuperInitialize(), activity, new InvokeMethod { TargetObject = new InArgument<List<bool>>(_ => accepted ?? new()), MethodName = "Add",
                Parameters = { new InArgument<bool>(result) } } }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [sink]).Invoke(TimeSpan.FromSeconds(15));
        return [.. sink.Records.Select(json => JsonSerializer.Deserialize<JsonElement>(json))];
    }

    [Fact]
    public void EveryInputReachesTheRecordAndTheTextsDoNot()
    {
        var accepted = new List<bool>();
        var record = Assert.Single(Run(Full(), accepted: accepted));
        Assert.Equal([true], accepted);
        string?[] expected = ["chat", "example", "demo-model", "demo-model-2", "resp-1", "talk-1", "helper", "lookup", "orders", "412", "0", "0.0021", "USD",
            "2000", "none", "allow", "approved", "reviewer-01", "2026-03-19T11:23:40.0000000Z", "completed", "no_key"];
        Assert.Equal(expected, new[]
        {
            "gen_ai.operation.name", "gen_ai.provider.name", "gen_ai.request.model", "gen_ai.response.model", "gen_ai.response.id", "gen_ai.conversation.id",
            "gen_ai.agent.name", "gen_ai.tool.name", Ai + "server", "gen_ai.usage.input_tokens", "gen_ai.usage.output_tokens", Ai + "cost_amount",
            Ai + "cost_currency", Ai + "duration_ms", Ai + "error_type", Ai + "verdict", Ai + "decision", Ai + "approver", Ai + "decision_time",
            Ai + "outcome", Ai + "hash_state"
        }.Select(name => record.TryGetProperty(name, out var value) ? value.ToString() : null));
        Assert.DoesNotContain("question", record.GetRawText());
        Assert.DoesNotContain("answer", record.GetRawText());
    }

    [Fact]
    public void EmptyNumbersAndTimesAreLeftOut()
    {
        var record = Assert.Single(Run(new() { Outcome = AiCallOutcome.Blocked, Tool = "lookup" }));
        Assert.DoesNotContain(record.EnumerateObject(), field => field.Name.Contains("usage") || field.Name.Contains("cost") ||
            field.Name.EndsWith("ai.duration_ms") || field.Name.EndsWith("decision_time") || field.Name.EndsWith("hash_state"));
    }

    // Whether a provider reports tokens or a reviewer decided is known only at run time.
    [Fact]
    public void ValuesThatNobodySetAtRunTimeAreLeftOut()
    {
        var (tokens, cost, elapsed, unset, decided) = (new Variable<long?>(), new Variable<decimal?>(), new Variable<TimeSpan?>(), new Variable<DateTime?>(), new Variable<DateTime>());
        WriteAiAuditRecord Write(InArgument<DateTime?> time) => new()
        {
            Outcome = AiCallOutcome.Completed, Tool = "lookup", InputTokens = tokens, OutputTokens = tokens, Cost = cost, CostCurrency = "USD",
            Duration = elapsed, Decision = "approved", DecisionTime = time
        };
        var sink = new Sink();
        var root = new Sequence
        {
            Variables = { tokens, cost, elapsed, unset, decided },
            // Studio offers DateTime first. Such a variable holds the default value until someone sets it.
            Activities = { new SuperInitialize(), Write(unset), Write(new InArgument<DateTime?>(context => decided.Get(context))) }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [sink]).Invoke(TimeSpan.FromSeconds(15));
        Assert.Equal(2, sink.Records.Count);
        Assert.All(sink.Records, json => Assert.DoesNotContain(JsonSerializer.Deserialize<JsonElement>(json).EnumerateObject(), field =>
            field.Name.Contains("usage") || field.Name.Contains("cost") || field.Name.EndsWith("ai.duration_ms") || field.Name.EndsWith("decision_time")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMissingRecordFailsTheStepOnlyOnRequest(bool required)
    {
        var accepted = new List<bool>();
        var write = new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Provider = "example", RequireRecord = required };
        var error = Record.Exception(() => Run(write, new Sink { Accepts = false }, accepted));
        Assert.Equal(required, error is InvalidOperationException);
        Assert.Equal(required ? [] : [false], accepted);
    }

    [Fact]
    public void StudioReportsAMissingOutcomeAndAnUnidentifiedCall()
    {
        var errors = ActivityValidationServices.Validate(new WriteAiAuditRecord()).Errors;
        Assert.Equal(["Outcome", "Provider"], errors.Select(error => error.Message.Contains("Outcome") ? "Outcome" : "Provider").Order());
        Assert.Empty(ActivityValidationServices.Validate(new WriteAiAuditRecord { Outcome = AiCallOutcome.Failed, Agent = "helper" }).Errors);
    }

    [Fact]
    public async Task TheDesignerShowsEveryPropertyWithItsDescription()
    {
        var type = typeof(WriteAiAuditRecord);
        using var stream = type.Assembly.GetManifestResourceStream("Super.Audit.Activities.Resources.ActivitiesMetadata.json")!;
        using var metadata = JsonDocument.Parse(stream);
        var entry = Assert.Single(metadata.RootElement.GetProperty("Activities").EnumerateArray(), item => item.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal(type.GetCustomAttribute<DescriptionAttribute>()!.Description, entry.GetProperty("DescriptionKey").GetString());
        Assert.Equal(typeof(WriteAiAuditRecordViewModel).FullName, entry.GetProperty("ViewModelType").GetString());
        var activity = Full();
        Assert.Equal("Write AI Audit Record", activity.DisplayName);
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);

        var declared = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        using var model = new WriteAiAuditRecordViewModel(new DesignServices());
        await model.InitializeAsync([.. declared.Select(property => new DisplayPropertyValue { Name = property.Name, Value = property.GetValue(activity), IsVisible = true })]);
        var shown = (await model.GetBrowsablePropertiesAsync()).ToDictionary(property => property.Name);
        Assert.All(declared, property => Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()!.Description, shown[property.Name].Tooltip));
        Assert.True(shown[nameof(activity.Outcome)].IsRequired);
        Assert.Equal([nameof(activity.Outcome), nameof(activity.Provider), nameof(activity.Model), nameof(activity.Tool), nameof(activity.Input), nameof(activity.Output)],
            shown.Values.Where(property => property.IsPrincipal).OrderBy(property => property.OrderIndex).Select(property => property.Name));
        Assert.Equal(AiCallOutcome.Completed, model.Outcome.Value);
        Assert.Same(activity.Input, model.Input.Value);
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }

    private sealed class Sink : IActivityExtension, IRunRecordSink
    {
        internal List<string> Records { get; } = [];
        internal bool Accepts { get; init; } = true;
        public string Name => nameof(Sink);
        public bool AppliesTo(Activity activity) => false;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }
        public void EnqueueRecord(SinkEvent record) => TryEnqueueRecord(record);

        public bool TryEnqueueRecord(SinkEvent record)
        {
            if (Accepts) Records.Add(record.Properties["Record"]);
            return Accepts;
        }
    }
}
