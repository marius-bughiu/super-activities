using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.CodingAgents.Activities.Tests;

#pragma warning disable SUPEREXP001 // The sink receives an experimental Abstractions contract.
/// <summary>One job with Super Initialize, its project settings, a Robot that logs and a destination for audit records.</summary>
internal sealed class Job
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private readonly RecordingExecutorRuntime _robot;
    private readonly RecordSink _sink = new();
    private readonly Activity _main;

    internal Job(Activity root, string? access = null, Dictionary<string, string>? settings = null, bool initialize = true,
        IActivityExtension? observer = null)
    {
        var values = new Dictionary<string, string>(settings ?? [])
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"fixture","mode":"hmac"}""",
            [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Join"
        };
        if (access != null) values[CodingAgentSettingKeys.MaxAccess] = access;
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        _robot = (RecordingExecutorRuntime)runtime;
        _robot.Settings = new Settings(values);
        var main = new Sequence { DisplayName = "Main" };
        if (initialize) main.Activities.Add(new SuperInitialize());
        main.Activities.Add(root);
        _main = main;
        App = new WorkflowApplication(main);
        if (initialize) App.UseSuperExtensions(main, observer == null ? [_sink] : [_sink, observer], captureArguments: observer != null, projectSettings: new RunConfiguration(runtime: runtime));
        App.Extensions.Add(runtime);
        App.OnUnhandledException = _ => UnhandledExceptionAction.Terminate;
        App.Completed = e => Ended.TrySetResult(e.TerminationException is { } error ? error : null);
        App.Aborted = e => Ended.TrySetResult(e.Reason);
    }

    internal WorkflowApplication App { get; }
    private TaskCompletionSource<Exception?> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal JsonElement[] Records => _sink.Records;
    internal List<string> Log => _robot.Messages;

    /// <summary>Runs the job to its end. Returns what ended it, or null.</summary>
    internal Task<Exception?> Run()
    {
        App.Run();
        return End();
    }

    internal Task<Exception?> End() => Ended.Task.WaitAsync(Limit);

    internal async Task Succeeds() => Assert.Null(await Run());

    internal async Task<T> Fails<T>() where T : Exception => Assert.IsType<T>(await Run());

    /// <summary>The keyed hash that a record contains instead of a text.</summary>
    internal static string Hash(string text) =>
        $"[hmac:{Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(text))).ToLowerInvariant()}]";

    internal static string? Field(JsonElement record, string name) => record.TryGetProperty(name, out var value) ? value.ToString() : null;

    internal static SecureString Secret(string text)
    {
        var secret = new SecureString();
        foreach (char letter in text) secret.AppendChar(letter);
        return secret;
    }

    internal sealed class Settings(Dictionary<string, string> values) : IActivitiesSettingsReader, IConfigurationAssetProvider
    {
        public string? GetValue(string name) => name == "Join" ? Convert.ToBase64String(Key) : null;

        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var text) & text is T;
            value = found ? (T)(object)text! : default!;
            return found;
        }
    }

    private sealed class RecordSink : IActivityExtension, IRunRecordSink
    {
        private readonly List<JsonElement> _records = [];
        internal JsonElement[] Records { get { lock (_records) return [.. _records]; } }
        public string Name => nameof(RecordSink);
        public bool AppliesTo(Activity activity) => false;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }
        public void EnqueueRecord(SinkEvent record) => TryEnqueueRecord(record);

        public bool TryEnqueueRecord(SinkEvent record)
        {
            lock (_records) _records.Add(JsonSerializer.Deserialize<JsonElement>(record.Properties["Record"]));
            return true;
        }
    }
}
#pragma warning restore SUPEREXP001

/// <summary>Reads outputs and runs code inside a workflow.</summary>
internal static class Make
{
    /// <summary>A step that runs while a scope is open.</summary>
    internal static Activity Step(Action action) => new CodeStep(action);

    /// <summary>An input with a fixed value, which a literal cannot be for lists and secrets.</summary>
    internal static InArgument<T> In<T>(T value) => new(_ => value);

    /// <summary>A variable that keeps its last value for the test.</summary>
    internal sealed class Slot<T>
    {
        internal T Value { get; set; } = default!;
        internal OutArgument<T> Out => new(new Keep<T>(this));
    }

    private sealed class Keep<T>(Slot<T> slot) : CodeActivity<System.Activities.Location<T>>
    {
        protected override System.Activities.Location<T> Execute(CodeActivityContext context) => new SlotLocation<T>(slot);
    }

    private sealed class SlotLocation<T>(Slot<T> slot) : System.Activities.Location<T>
    {
        public override T Value { get => slot.Value; set => slot.Value = value; }
    }

    private sealed class CodeStep(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }
}
