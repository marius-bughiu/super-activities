using System.Activities;
using System.Activities.XamlIntegration;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class RegistrationTests : IDisposable
{
    private readonly IExecutorRuntime? _previousHost = SuperRuntime.Host;
    private readonly IActivitiesSettingsReader? _previousSettings = SuperRuntime.ProjectSettings;

    public void Dispose()
    {
        SuperRuntime.Host = _previousHost;
        SuperRuntime.ProjectSettings = _previousSettings;
    }

    [Fact]
    public void SuperInitializeFindsTheProjectDependencyOnceWithoutAnAppInsightsActivity()
    {
        // Keep both the XAML and this test method free of references to App Insights types.
        const string assemblyName = "Super.AppInsights.Activities";
        const string typeName = assemblyName + ".AppInsightsActivityExtension";
        var inventory = RunProject(withDependency: true);

        var context = AssemblyLoadContext.GetLoadContext(typeof(SuperInitialize).Assembly)!;
        var assembly = Assert.Single(context.Assemblies, a => a.GetName().Name == assemblyName);
        using var file = File.OpenRead(assembly.Location);
        Assert.Contains(typeName, inventory);
        Assert.Contains("Version=" + assembly.GetName().Version, inventory);
        Assert.Contains("SHA-256=" + Convert.ToHexString(SHA256.HashData(file)), inventory, StringComparison.OrdinalIgnoreCase);

        // A later job in the same process must neither reuse the instance nor infer a dependency
        // from the already loaded assembly.
        Assert.Contains("none", RunProject(withDependency: false));
        Assert.Contains("none", RunProject(withDependency: true, "Another.Project.Extension"));
        Assert.Contains(typeName, RunProject(withDependency: true, typeName));
    }

    [Fact]
    public void CreatingAClientDoesNotRouteOtherWorkflowsToIt()
    {
        var channel = new StubTelemetryChannel();
        using var configuration = new TelemetryConfiguration
        {
            ConnectionString = $"InstrumentationKey={Guid.Empty}",
            TelemetryChannel = channel,
        };
        var settings = new Settings(new Dictionary<string, object> { [AppInsightsSettingKeys.EventName] = "Step" });
        using var extension = AppInsights.CreateFromProjectSettings(settings, configuration);
        var root = new TrackEvent { EventName = "OrderPlaced" };
        var attached = new WorkflowInvoker(root).UseSuperExtensions(root, [extension]);

        new WorkflowInvoker(root).Invoke();
        Assert.Empty(channel.Sent);
        attached.Invoke();
        Assert.Single(channel.Sent.OfType<EventTelemetry>(), item => item.Name == "OrderPlaced");
        Assert.Contains(channel.Sent.OfType<EventTelemetry>(), item => item.Name == "Step");

        extension.Dispose();
        Assert.False(channel.Disposed);
    }

    private static string RunProject(bool withDependency, string? allowList = null)
    {
        var project = Directory.CreateTempSubdirectory("super-project-");
        try
        {
            File.WriteAllText(Path.Combine(project.FullName, "project.json"), withDependency
                ? """{"dependencies":{"M.Super.AppInsights.Activities":"[1.0.0]"}}"""
                : """{"dependencies":{}}""");
            var runtime = TestRobot.Create(project.FullName, allowList == null ? null : new Settings(new Dictionary<string, object>
            {
                [SuperExtensionsSettingKeys.AllowedExtensionTypes] = allowList,
            }));
            using var xaml = new StringReader("""
                <Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                          xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions">
                  <super:SuperInitialize />
                  <super:SuperInitialize />
                </Sequence>
                """);
            var invoker = new WorkflowInvoker(ActivityXamlServices.Load(xaml));
            invoker.Extensions.Add(runtime);
            invoker.Invoke();
            return Assert.Single(((TestRobot)runtime).Messages, m => m.Contains("extension inventory", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }
}
