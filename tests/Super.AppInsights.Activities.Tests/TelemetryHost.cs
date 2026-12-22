using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.AppInsights.Activities.Tests;

/// <summary>A self-hosted client whose workflow calls all write to one recording sink.</summary>
internal sealed class TelemetryHost : IDisposable
{
    private readonly AppInsightsActivityExtension _extension;

    public RecordingSink Sink { get; } = new();

    public TelemetryHost(AppInsightsSettings? settings = null)
    {
        _extension = AppInsights.Create(settings ?? new AppInsightsSettings(), Sink);
    }

    public void Run(Activity activity, IExecutorRuntime? runtime = null, IActivitiesSettingsReader? projectSettings = null)
    {
        var root = new Sequence { Activities = { activity } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [_extension], _extension.CapturesArguments, projectSettings);
        if (runtime != null) invoker.Extensions.Add(runtime);
        invoker.Invoke();
    }

    public void Dispose()
    {
        _extension.Dispose();
        Sink.Dispose();
    }
}
