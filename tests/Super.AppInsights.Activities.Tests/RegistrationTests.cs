using System.Activities;
using System.Activities.XamlIntegration;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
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

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("  \"  ")]
    [InlineData("  '  ")]
    public async Task OriginalProjectSettingSendsToTheConfiguredEndpoint(string wrapper)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var key = Guid.NewGuid().ToString();
        string value = $"{wrapper}InstrumentationKey={key};IngestionEndpoint=http://{listener.LocalEndpoint}/;{wrapper}";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var receiver = ReceiveBatchesAsync(listener, deadline.Token);
        TestRobot robot;
        string payload;
        try
        {
            robot = await Task.Run(() => InvokeProject(true, LegacySettings(value))).WaitAsync(deadline.Token);
        }
        finally
        {
            await deadline.CancelAsync();
            payload = await receiver;
        }
        Assert.Contains("AppInsightsActivityExtension", Inventory(robot));
        Assert.DoesNotContain(robot.Log, m => m.EventType is TraceEventType.Warning or TraceEventType.Error);
        Assert.DoesNotContain(robot.Log, m => m.Message.Contains(key));
        Assert.Contains(key, payload);
        Assert.Contains("ActivityName", payload);
    }

    [Fact]
    public void MissingInstrumentationKeyLeavesTheExtensionRegisteredAndLogsOneErrorAcrossBothInitializations()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var robot = InvokeProject(true, LegacySettings($"IngestionEndpoint=http://{listener.LocalEndpoint}/"));

        Assert.Contains("AppInsightsActivityExtension", Inventory(robot));
        var error = Assert.Single(robot.Log, m => m.EventType == TraceEventType.Error);
        Assert.Contains("InstrumentationKey", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(robot.Log, m => m.EventType == TraceEventType.Warning);
        Assert.DoesNotContain(robot.Log, m => m.Message.Contains(listener.LocalEndpoint.ToString()!));
        Assert.False(listener.Pending());
    }

    // Keep this literal independent of the current designer keys to detect a breaking rename.
    private static Settings LegacySettings(string value) =>
        new(new Dictionary<string, object> { ["Super.AppInsights.InstrumentationKey"] = value });

    private static async Task<string> ReceiveBatchesAsync(TcpListener listener, CancellationToken token)
    {
        // The SDK may send some events in the background before the root flush.
        var payload = new StringBuilder();
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return payload.ToString(); }
            using (client)
            {
                using var stream = client.GetStream();
                var body = await DeliveryTests.ReadPostAsync(stream, token);
                using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                payload.Append(reader.ReadToEnd());
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
            }
        }
    }

    private static string RunProject(bool withDependency, string? allowList = null)
        => Inventory(InvokeProject(withDependency, allowList == null ? null : new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = allowList,
        })));

    private static string Inventory(TestRobot robot) => Assert.Single(robot.Log,
        m => m.Message.Contains("extension inventory", StringComparison.OrdinalIgnoreCase)).Message;

    private static TestRobot InvokeProject(bool withDependency, IActivitiesSettingsReader? settings)
    {
        var project = Directory.CreateTempSubdirectory("super-project-");
        try
        {
            File.WriteAllText(Path.Combine(project.FullName, "project.json"), withDependency
                ? """{"dependencies":{"M.Super.AppInsights.Activities":"[1.0.1]"}}"""
                : """{"dependencies":{}}""");
            var runtime = TestRobot.Create(project.FullName, settings);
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
            return (TestRobot)runtime;
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }
}
