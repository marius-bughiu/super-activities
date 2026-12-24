using UiPath.Activities.Api.Base;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class AppInsightsDesignRegistrationTests
{
    [Fact]
    public void RegistersCategoryWithAllSettings()
    {
        var settings = new StubSettingsService();

        AppInsightsDesignRegistration.Register(settings);

        var category = Assert.Single(settings.Categories);
        Assert.Equal(AppInsightsSettingKeys.Category, category.Key);
        Assert.Equal("App Insights", category.Header);

        var connection = Assert.IsType<SingleValueEditorDescription<string>>(
            Assert.Single(settings.Settings, s => s.Key == "Super.AppInsights.InstrumentationKey"));
        Assert.Equal("Connection string", connection.Label);
        Assert.Empty(connection.Validate(string.Empty));
        Assert.Empty(connection.Validate("asset:Monitoring"));
        Assert.NotEmpty(connection.Validate("asset: "));
        Assert.Empty(connection.Validate(Guid.Empty.ToString()));
        Assert.Empty(connection.Validate($"  'InstrumentationKey={Guid.Empty};EndpointSuffix=applicationinsights.us' "));
        Assert.Contains("InstrumentationKey", connection.Validate("EndpointSuffix=applicationinsights.us"));
        Assert.Contains(settings.Settings, s => s.Key == AppInsightsSettingKeys.Enabled && s.Label == "Enabled");
        Assert.Contains(settings.Settings, s => s.Key == AppInsightsSettingKeys.CaptureArguments && s.Label == "Capture arguments");
        Assert.Contains(settings.Settings, s => s.Key == AppInsightsSettingKeys.EventName && s.Label == "Event name");
        var auth = Assert.IsType<SingleValueEditorDescription<string>>(
            Assert.Single(settings.Settings, s => s.Key == AppInsightsSettingKeys.Authentication));
        Assert.Equal("ConnectionString", auth.DefaultValue);
        Assert.Contains(settings.Settings, s => s.Key == AppInsightsSettingKeys.ClientId && s.Label == "Client ID");
        Assert.Contains(settings.Settings, s => s.Key == AppInsightsSettingKeys.TenantId && s.Label == "Tenant ID");
        Assert.DoesNotContain(settings.Settings, s => s.Key.Contains("secret", StringComparison.OrdinalIgnoreCase));
        var storage = Assert.IsType<SingleValueEditorDescription<bool>>(
            Assert.Single(settings.Settings, s => s.Key == AppInsightsSettingKeys.OfflineStorage));
        Assert.False(storage.DefaultValue);

        var versioned = Assert.IsType<SingleValueEditorDescription<bool>>(
            Assert.Single(settings.Settings, s => s.Key == "Super.AppInsights.UseVersionedDimensions"));
        Assert.Equal("Use versioned dimensions", versioned.Label);
        Assert.Contains("job ID", versioned.Description);
        Assert.False(versioned.DefaultValue);
        Assert.False(new AppInsightsSettings().UseVersionedDimensions);

        foreach (var (key, label) in new[]
        {
            ("Super.AppInsights.LegacyEvents", "Legacy events"),
            ("Super.AppInsights.CaptureExceptionMessages", "Capture exception messages"),
        })
        {
            var option = Assert.IsType<SingleValueEditorDescription<bool>>(Assert.Single(settings.Settings, s => s.Key == key));
            Assert.Equal((label, false), (option.Label, option.DefaultValue));
            var on = AppInsightsSettings.FromProjectSettings(new Settings(new() { [key] = true }));
            Assert.Equal((key.EndsWith("LegacyEvents"), key.EndsWith("Messages")), (on.LegacyEvents, on.CaptureExceptionMessages));
        }
        var defaults = new AppInsightsSettings();
        Assert.False(defaults.LegacyEvents || defaults.CaptureExceptionMessages);

        var timeout = Assert.IsType<SingleValueEditorDescription<int>>(
            Assert.Single(settings.Settings, s => s.Key == AppInsightsSettingKeys.FlushTimeoutSeconds));
        Assert.Equal("Flush timeout (seconds)", timeout.Label);
        Assert.Equal(5, timeout.DefaultValue);
        Assert.Equal(timeout.DefaultValue, new AppInsightsSettings().FlushTimeoutSeconds);
        Assert.Empty(timeout.Validate(1));
        Assert.Empty(timeout.Validate(30));
        Assert.NotEmpty(timeout.Validate(0));
        Assert.NotEmpty(timeout.Validate(31));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    [InlineData("invalid", false)]
    [InlineData(null, false)]
    public void VersionedDimensionsRequireExplicitOptIn(object? value, bool expected)
    {
        var values = new Dictionary<string, object>();
        if (value != null) values["Super.AppInsights.UseVersionedDimensions"] = value;
        var settings = AppInsightsSettings.FromProjectSettings(new Settings(values));
        Assert.Equal(expected, settings.UseVersionedDimensions);
    }

    [Fact]
    public void ReadsIdentityAndStorageForTheCurrentExecutionMode()
    {
        var settings = AppInsightsSettings.FromProjectSettings(new Settings(new Dictionary<string, object>
        {
            ["Super.AppInsights.Authentication"] = "ServicePrincipal",
            ["Super.AppInsights.TenantId"] = "directory",
            ["Super.AppInsights.ClientId"] = "application",
            ["Super.AppInsights.OfflineStorage"] = "true",
        }));
        Assert.Equal("ServicePrincipal", settings.Authentication);
        Assert.Equal("directory", settings.TenantId);
        Assert.Equal("application", settings.ClientId);
        Assert.True(settings.OfflineStorage);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(30, 30)]
    [InlineData(-1, 5)]
    [InlineData(0, 5)]
    [InlineData(31, 5)]
    public void DirectAndProjectTimeoutsUseTheSameBounds(int value, int expected)
    {
        var direct = new AppInsightsSettings { FlushTimeoutSeconds = value };
        Assert.Equal(expected, direct.FlushTimeoutSeconds);
        Assert.Equal(expected, AppInsightsSettings.FromProjectSettings(new TimeoutReader(value)).FlushTimeoutSeconds);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("31", 5)]
    [InlineData("1,5", 5)]
    [InlineData("invalid", 5)]
    [InlineData(null, 5)]
    public void ReadsTimeoutFromProjectTextOrUsesDefault(string? text, int expected)
    {
        Assert.Equal(expected, AppInsightsSettings.FromProjectSettings(new TimeoutReader(text)).FlushTimeoutSeconds);
    }

    private sealed class TimeoutReader(object? timeout) : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            if (key == AppInsightsSettingKeys.FlushTimeoutSeconds && timeout is T typed)
            {
                value = typed;
                return true;
            }
            value = default!;
            return false;
        }
    }
}
