using System.Diagnostics;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ConnectionTests : IDisposable
{
    private const string Key = "00000000-0000-0000-0000-000000000000";
    private const string Pair = "InstrumentationKey=" + Key;
    private readonly UiPath.Robot.Activities.Api.IExecutorRuntime? _previous = SuperRuntime.Host;
    private readonly TestRobot _robot;

    public ConnectionTests()
    {
        SuperRuntime.Host = TestRobot.Create();
        _robot = (TestRobot)SuperRuntime.Host;
    }

    public void Dispose() => SuperRuntime.Host = _previous;

    [Theory]
    [InlineData("secret", "GUID")]
    [InlineData("InstrumentationKey=secret", "GUID")]
    [InlineData("InstrumentationKey= ", "InstrumentationKey is required")]
    [InlineData(Pair + ";ApplicationId=secret\"", "quotes")]
    [InlineData("'" + Pair + "\"", "quotes")]
    [InlineData("LiveEndpoint=https://secret.example", "InstrumentationKey")]
    [InlineData(Pair + ";secret", "name=value")]
    [InlineData(Pair + ";secret=a=b", "name=value")]
    [InlineData(Pair + ";=secret", "name=value")]
    [InlineData(Pair + ";secret=", "name=value")]
    [InlineData(Pair + ";instrumentationKEY=secret", "more than once")]
    [InlineData(Pair + ";Authorization=secret", "Authorization")]
    [InlineData(Pair + ";EndpointSuffix=https://secret.example/", "EndpointSuffix")]
    [InlineData(Pair + ";EndpointSuffix=secret.example;Location=bad.region", "Location")]
    [InlineData(Pair + ";IngestionEndpoint=secret", "IngestionEndpoint")]
    [InlineData(Pair + ";IngestionEndpoint=ftp://secret.example", "IngestionEndpoint")]
    [InlineData(Pair + ";IngestionEndpoint=https://secret@ingest.example", "IngestionEndpoint")]
    [InlineData(Pair + ";LiveEndpoint=https://ingest.example/?secret", "LiveEndpoint")]
    [InlineData(Pair + ";SnapshotEndpoint=https://ingest.example/#secret", "SnapshotEndpoint")]
    [InlineData(Pair + ";ProfilerEndpoint=secret", "ProfilerEndpoint")]
    public void InvalidSettingLogsOnlyOneSafeErrorAndDoesNotSend(string input, string reason)
    {
        using var extension = AppInsights.Create(new AppInsightsSettings { InstrumentationKey = input, CaptureArguments = true });
        Assert.False(extension.CapturesArguments);
        extension.TrackCustomEvent("ignored", null);
        extension.Flush();
        var error = Assert.Single(_robot.Log);
        Assert.Equal(TraceEventType.Error, error.EventType);
        Assert.Contains(reason, error.Message);
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain(Key, error.Message);
    }

    [Fact]
    public void LimitAppliesToTheConnectionStringInsideTheQuotes()
    {
        var value = (Pair + ";EndpointSuffix=example.test;ApplicationId=").PadRight(4096, 'a');
        using var valid = AppInsights.Create(new AppInsightsSettings { InstrumentationKey = $"  \"{value}\"  " });
        Assert.Empty(_robot.Log);
        using var invalid = AppInsights.Create(new AppInsightsSettings { InstrumentationKey = value + "b" });
        var error = Assert.Single(_robot.Log);
        Assert.Equal(TraceEventType.Error, error.EventType);
        Assert.Contains("4,096", error.Message);
    }

    [Fact]
    public void RetainsPortalFieldsWhenNormalizing()
    {
        var connection = AppInsightsConnection.Parse(
            $" {Pair}; EndpointSuffix = applicationinsights.us; ApplicationId=example; AADAudience=https://monitor.azure.us; ");
        Assert.Null(connection.Error);
        Assert.False(connection.UsesGlobalEndpoint);
        Assert.Equal(Pair + ";EndpointSuffix=applicationinsights.us;ApplicationId=example;AADAudience=https://monitor.azure.us", connection.Value);
    }

    [Fact]
    public void DisabledClientDoesNotRequestSharedCapture()
    {
        using var configuration = new TelemetryConfiguration { ConnectionString = Pair, TelemetryChannel = new StubTelemetryChannel() };
        using var extension = AppInsights.Create(new AppInsightsSettings { Enabled = false, CaptureArguments = true }, configuration);
        Assert.False(extension.CapturesArguments);
    }

    [Fact]
    public void CallerConfigurationTakesPrecedenceOverProjectText()
    {
        var channel = new StubTelemetryChannel();
        using var configuration = new TelemetryConfiguration { ConnectionString = Pair, TelemetryChannel = channel };
        using var extension = AppInsights.Create(new AppInsightsSettings { InstrumentationKey = "invalid" }, configuration);
        extension.TrackCustomEvent("test", null);
        Assert.Single(channel.Sent);
        Assert.Empty(_robot.Log);
    }
}
