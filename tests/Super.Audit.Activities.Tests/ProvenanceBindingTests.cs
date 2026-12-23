using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Extensions;
using Xunit;

namespace Super.Audit.Activities.Tests;

#pragma warning disable SUPEREXP001
public sealed class ProvenanceBindingTests
{
    private const string LateSetting = "Super.Tests.LateSetting";

    [Fact]
    public void SuccessfulRetryAfterLateFailureReplacesTheHeaderUnderTheNewPolicy()
    {
        var records = new List<string>();
        var record = new Variable<string>("record");
        AddToCollection<string> Save() => new()
        {
            Collection = new InArgument<ICollection<string>>(_ => records),
            Item = record
        };
        var root = new Sequence
        {
            Variables = { record },
            Activities =
            {
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { LateSetting, "asset:Missing" } })
                },
                new GetJobProvenance { Record = record },
                Save(),
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(context => RetrySettings(context))
                },
                new GetJobProvenance { Record = record },
                Save()
            }
        };

        new WorkflowInvoker(root).UseSuperExtensions(root, [new JobProvenanceExtension()])
            .Invoke(TimeSpan.FromSeconds(15));

        Assert.Equal(2, records.Count);
        using var first = JsonDocument.Parse(records[0]);
        using var retry = JsonDocument.Parse(records[1]);
        Assert.Equal(first.RootElement.GetProperty("provenanceId").GetGuid(),
            retry.RootElement.GetProperty("provenanceId").GetGuid());
        static JsonElement Version(JsonDocument snapshot) =>
            snapshot.RootElement.GetProperty("data").GetProperty("job").GetProperty("dotNetVersion");
        Assert.False(string.IsNullOrEmpty(Version(first).GetString()));
        Assert.Null(Version(retry).GetString());
    }

    private static Dictionary<string, string> RetrySettings(ActivityContext context)
    {
        var resolver = SuperExtensions.ConfigurationForRun(context);
        Assert.Throws<ConfigurationFailure>(() => resolver.Resolve(LateSetting));
        return new() { [LateSetting] = "available", [SuperExtensionsSettingKeys.SensitiveNames] = "dotNetVersion" };
    }

    [Fact]
    public void PortableObserverCanJoinTheRunStartAndCompletionToTheHeader()
    {
        var observer = new Observer();
        var root = new Sequence { Activities = { new SuperInitialize() } };
        new WorkflowInvoker(root).UseSuperExtensions(root,
            [SuperExtensions.Adapt(observer), new JobProvenanceExtension()]).Invoke(TimeSpan.FromSeconds(15));

        using var header = JsonDocument.Parse(Assert.Single(observer.Headers));
        var id = header.RootElement.GetProperty("provenanceId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal([(RunStage.Started, id), (RunStage.Completed, id)], observer.Stages);
    }

    private sealed class Observer : IActivityObserver, IRunRecordSink
    {
        public string Name => "PortableObserver";
        public ObserverCapabilities Capabilities => ObserverCapabilities.Lifecycle;
        public List<(RunStage, Guid)> Stages { get; } = [];
        public List<string> Headers { get; } = [];

        public void OnRun(RunObservation observation) =>
            Stages.Add((observation.Stage, observation.Run.ProvenanceId));

        public void EnqueueRecord(SinkEvent record)
        {
            if (record.Name == ProvenanceSession.Kind) Headers.Add(record.Properties["Record"]);
        }
    }

    [Fact]
    public void ExistingRunContextImplementationsDefaultToNoCorrelation()
    {
        IRunContext run = new LegacyContext(Guid.NewGuid(), Guid.NewGuid().ToString("N"), null, null, null, null);
        Assert.Equal(Guid.Empty, run.ProvenanceId);
    }

    private sealed record LegacyContext(Guid WorkflowInstanceId, string TraceId, Guid? JobId,
        string? ProcessName, string? ProcessVersion, string? ProjectId) : IRunContext;
}
#pragma warning restore SUPEREXP001
