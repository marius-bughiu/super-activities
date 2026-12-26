using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using Azure.Core;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class AzureMonitorEventSinkTests
{
    private static string Connection => $"InstrumentationKey={Guid.NewGuid()};EndpointSuffix=applicationinsights.us";
    private static readonly Uri EastUs = new("https://eastus-8.in.applicationinsights.azure.com/v2.1/track");

    [Fact]
    public void SharingAResourceDoesNotShareCredentialsOrEvents()
    {
        var settings = new AppInsightsSettings { Authentication = "ManagedIdentity" };
        var connection = AppInsightsIdentity.NormalizeAudience(settings, Connection);
        using var first = new TestIngestion();
        using var second = new TestIngestion();
        var tokenA = new FakeCredential("A");
        var tokenB = new FakeCredential("B");
        using var senderA = new AzureMonitorEventSink(connection, tokenA, null, first.Transport);
        using var senderB = new AzureMonitorEventSink(connection, tokenB, null, second.Transport);
        senderA.TrackEvent("one", new Dictionary<string, string>());
        senderB.TrackEvent("two", new Dictionary<string, string>());
        senderB.Flush();
        senderA.Flush();

        Assert.Equal("https://monitor.azure.us/.default", tokenA.Scope);
        Assert.Equal(tokenA.Scope, tokenB.Scope);
        Assert.Equal("Bearer A", Assert.Single(first.Authorization));
        Assert.Equal("Bearer B", Assert.Single(second.Authorization));
        Assert.Equal("one", Assert.Single(first.Events).GetProperty("data").GetProperty("baseData").GetProperty("name").GetString());
        Assert.Equal("two", Assert.Single(second.Events).GetProperty("data").GetProperty("baseData").GetProperty("name").GetString());
    }

    [Fact]
    public void LegacyEventSurvivesUnsampledTraceAndCallerSuppliedRoutingProperties()
    {
        using var receiver = new TestIngestion();
        var connection = Connection;
        using var sender = new AzureMonitorEventSink(connection, null, null, receiver.Transport);
        using var activity = new Activity("unsampled").SetIdFormat(ActivityIdFormat.W3C).Start();
        activity.ActivityTraceFlags = ActivityTraceFlags.None;
        var properties = new Dictionary<string, string>
        {
            ["OrderId"] = "42",
            ["microsoft.custom_event.name"] = "ignored",
            ["microsoft.instrumentation_key"] = Guid.NewGuid().ToString(),
            ["super.property.microsoft.custom_event.name"] = "existing",
            ["ai.device.id"] = "123",
            ["uipath.fake"] = "fake",
            ["{OriginalFormat}"] = "format",
        };
        sender.TrackEvent("OrderPlaced", properties);
        sender.Flush();

        Assert.Null(Assert.Single(receiver.Authorization));
        var item = Assert.Single(receiver.Events);
        Assert.Contains(item.GetProperty("iKey").GetString()!, connection);
        var data = item.GetProperty("data");
        Assert.Equal("EventData", data.GetProperty("baseType").GetString());
        var payload = data.GetProperty("baseData");
        Assert.Equal("OrderPlaced", payload.GetProperty("name").GetString());
        var dimensions = payload.GetProperty("properties");
        Assert.Equal(properties.Count, dimensions.EnumerateObject().Count());
        foreach (var (key, value) in properties)
            Assert.Equal(value, dimensions.GetProperty(key == "OrderId" ? key : "super.property." + key).GetString());
    }

    [Theory]
    [InlineData("https://westus-0.in.applicationinsights.azure.com/v2.1/track", true)]
    [InlineData("https://collector.example/v2.1/track", false)]
    [InlineData("https://applicationinsights.azure.com.example/v2.1/track", false)]
    [InlineData("http://westus-0.in.applicationinsights.azure.com/v2.1/track", false)]
    public void ARedirectCannotMoveEventsOutsideAzure(string target, bool followed)
    {
        using var receiver = new TestIngestion { Redirect = target };
        using var sender = new AzureMonitorEventSink(
            $"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint={EastUs.GetLeftPart(UriPartial.Authority)}",
            null, null, receiver.Transport);
        sender.TrackEvent("one", new Dictionary<string, string>());
        var failure = Record.Exception(sender.Flush);

        Assert.Equal(followed, failure == null);
        Assert.Equal(followed ? [EastUs, new Uri(target)] : [EastUs], receiver.Destinations);
    }

    [Fact]
    public void PartialAcceptanceReportsStatusAndTheNextBatchCanRecover()
    {
        using var receiver = new TestIngestion { Status = HttpStatusCode.PartialContent };
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        sender.TrackEvent("one", new Dictionary<string, string>());
        Assert.Equal(206, Assert.Throws<IngestionException>(sender.Flush).Status);
        receiver.Status = HttpStatusCode.OK;
        sender.TrackEvent("two", new Dictionary<string, string>());
        sender.Flush();
    }

    [Fact]
    public void StorageIsStablePerResourceAndIdentityWithoutClearTextIdentifiers()
    {
        var connection = Connection;
        var settings = new AppInsightsSettings { Authentication = "ManagedIdentity", ClientId = Guid.NewGuid().ToString() };
        var first = AzureMonitorEventSink.StorageDirectory(settings, connection);
        Assert.DoesNotContain(settings.ClientId, first);
        Assert.Equal(first, AzureMonitorEventSink.StorageDirectory(settings, connection));
        var restricted = AzureMonitorEventSink.StorageDirectory(settings, connection, "private-egress-profile");
        Assert.NotEqual(first, restricted);
        Assert.DoesNotContain("private-egress-profile", restricted);
        Assert.NotEqual(restricted, AzureMonitorEventSink.StorageDirectory(settings, connection, "other-profile"));
        Assert.NotEqual(first, AzureMonitorEventSink.StorageDirectory(settings, Connection));
        settings.ClientId = null;
        Assert.NotEqual(first, AzureMonitorEventSink.StorageDirectory(settings, connection));
    }

    [Fact]
    public void DisposingReleasesTheCredentialEvenIfNoOtherRunUsesTheSameResource()
    {
        var reference = SendAndDispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(reference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SendAndDispose()
    {
        using var receiver = new TestIngestion();
        var credential = new FakeCredential("short-lived");
        using var sender = new AzureMonitorEventSink(Connection, credential, null, receiver.Transport);
        sender.TrackEvent("one", new Dictionary<string, string>());
        sender.Flush();
        return new WeakReference(credential);
    }

    private sealed class FakeCredential(string token) : TokenCredential
    {
        internal string? Scope { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scope = requestContext.Scopes.Single();
            return new AccessToken(token, DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }
}
