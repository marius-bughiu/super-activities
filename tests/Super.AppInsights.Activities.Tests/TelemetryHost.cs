using System.Activities;
using System.Activities.Statements;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.AppInsights.Activities.Tests;

/// <summary>A self-hosted client whose workflow calls all write to one test channel.</summary>
internal sealed class TelemetryHost : IDisposable
{
    private readonly TelemetryConfiguration _configuration;
    private readonly AppInsightsActivityExtension _extension;

    public StubTelemetryChannel Channel { get; } = new();

    public TelemetryHost(AppInsightsSettings? settings = null)
    {
        _configuration = new TelemetryConfiguration
        {
            ConnectionString = $"InstrumentationKey={Guid.Empty}",
            TelemetryChannel = Channel,
        };
        _extension = AppInsights.Create(settings ?? new AppInsightsSettings(), _configuration);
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
        _configuration.Dispose();
    }
}
