using System.Diagnostics;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ConnectionTests
{
    private const string Key = "00000000-0000-0000-0000-000000000000";
    private const string Pair = "InstrumentationKey=" + Key;
    private readonly TestRobot _robot = (TestRobot)TestRobot.Create();

    private AppInsightsActivityExtension CreateForRobot(AppInsightsSettings settings, IAppInsightsEventSink? sink = null)
    {
        using var scope = new RuntimeScope((IExecutorRuntime)_robot);
        return AppInsights.Create(settings, sink);
    }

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
        using var extension = CreateForRobot(new AppInsightsSettings { InstrumentationKey = input, CaptureArguments = true });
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
        using var valid = CreateForRobot(new AppInsightsSettings { InstrumentationKey = $"  \"{value}\"  " });
        Assert.Empty(_robot.Log);
        using var invalid = CreateForRobot(new AppInsightsSettings { InstrumentationKey = value + "b" });
        var error = Assert.Single(_robot.Log);
        Assert.Equal(TraceEventType.Error, error.EventType);
        Assert.Contains("4,096", error.Message);
    }

    [Fact]
    public void OversizeIngestionFieldsFailBeforeTheSdkCanChooseAnEndpoint()
    {
        var value = (Pair + ";IngestionEndpoint=https://private.example/").PadRight(4095, 'a') + "/";
        using var extension = CreateForRobot(new AppInsightsSettings { InstrumentationKey = value, CaptureArguments = true });
        Assert.False(extension.CapturesArguments);
        var error = Assert.Single(_robot.Log);
        Assert.Equal(TraceEventType.Error, error.EventType);
        Assert.Contains("too long", error.Message);
        Assert.DoesNotContain("private", error.Message);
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
    public void InvalidIdentityLeavesTheExtensionDormantWithoutFallingBackToKeyAuthentication()
    {
        using var extension = CreateForRobot(new AppInsightsSettings
        {
            InstrumentationKey = Pair,
            Authentication = "secret",
            CaptureArguments = true,
        });
        Assert.False(extension.CapturesArguments);
        extension.TrackCustomEvent("ignored", null);
        extension.Flush();
        var error = Assert.Single(_robot.Log);
        Assert.Equal(TraceEventType.Error, error.EventType);
        Assert.Contains("Authentication", error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public void DisabledClientDoesNotRequestSharedCapture()
    {
        using var sink = new RecordingSink();
        using var extension = CreateForRobot(new AppInsightsSettings { Enabled = false, CaptureArguments = true }, sink);
        Assert.False(extension.CapturesArguments);
    }

    [Fact]
    public void CallerSinkTakesPrecedenceOverProjectText()
    {
        using var sink = new RecordingSink();
        using var extension = CreateForRobot(new AppInsightsSettings { InstrumentationKey = "invalid" }, sink);
        extension.TrackCustomEvent("test", null);
        extension.Flush();
        var item = Assert.Single(sink.Sent);
        Assert.Equal("test", item.Name);
        Assert.Empty(item.Properties);
        Assert.Empty(_robot.Log);
    }
}
