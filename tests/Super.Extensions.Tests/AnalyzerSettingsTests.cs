using UiPath.Activities.Api.Base;
using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.AnalyzerProxy;

namespace Super.Extensions.Tests;

public sealed class AnalyzerSettingsTests
{
    private const string Capture = "Super.AppInsights.CaptureArguments";
    private const string Enabled = "Super.AppInsights.Enabled";
    private const string TraceCapture = "Super.OpenTelemetry.CaptureArguments";
    private const string Connection = "Super.AppInsights.InstrumentationKey";
    private const string Rules = SuperExtensionsSettingKeys.ActivityRules;
    private const string Policy = SuperExtensionsSettingKeys.RedactionPolicy;
    private const string Restrict = """[{"type":"System.Activities.Statements.WriteLine","arguments":["Text"]}]""";

    [Theory]
    [InlineData(Connection)]
    [InlineData("Super.AppInsights.ClientSecret")]
    [InlineData("Super.OpenTelemetry.Headers")]
    [InlineData("Super.OpenTelemetry.ApiKey")]
    [InlineData("Super.Siem.Splunk.Token")]
    [InlineData("Super.Siem.Sentinel.ClientSecret")]
    [InlineData("Super.Siem.Sentinel.CertificatePassword")]
    [InlineData("Super.Audit.Trail.Azure.ClientSecret")]
    [InlineData("Super.Audit.Trail.Azure.CertificatePassword")]
    [InlineData("Super.Audit.Trail.Aws.SecretAccessKey")]
    [InlineData("Super.Audit.Trail.Aws.SessionToken")]
    [InlineData("Super.Extensions.ProxyPassword")]
    [InlineData("Super.Extensions.RedactionHmacKey")]
    [InlineData("Super.Orchestrator.ClientSecret")]
    [InlineData("Super.Orchestrator.PersonalAccessToken")]
    public void StoredEvenWhenDisabledButAnAssetReferenceIsSafe(string key)
    {
        bool Stored(string text) => AnalyzerSettings.HasStoredValue(new DictionarySettingsReader(new()
        {
            [Enabled] = false,
            [key] = text
        }));

        Assert.True(Stored(" synthetic-literal "));
        Assert.True(Stored("asset:  "));
        Assert.False(Stored("  AsSeT: Test binding  "));
        Assert.False(Stored(""));
        Assert.False(Stored(" \t "));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    [InlineData("InstrumentationKey=00000000-0000-0000-0000-000000000001;IngestionEndpoint=https://example.invalid")]
    public void BothAppInsightsRoutingFormatsUseTheOriginalKey(string destination)
    {
        var reader = new ObservedReader(new() { [Connection] = destination });
        Assert.True(AnalyzerSettings.HasStoredValue(reader));
        Assert.Equal(Connection, Assert.Single(reader.Reads));
    }

    [Fact]
    public void OnlyKnownStorageKeysAreInspectedAndFailuresDoNotHideLaterOnes()
    {
        Assert.False(AnalyzerSettings.HasStoredValue(null));
        var settings = new ObservedReader(new()
        {
            ["Super.AppInsights.ClientId"] = "client",
            ["Super.AppInsights.TenantId"] = "tenant",
            ["Other.Sink.Secret"] = "unrelated",
            [Connection] = "asset:LocalBinding"
        });
        Assert.False(AnalyzerSettings.HasStoredValue(settings));
        Assert.Equal(15, settings.Reads.Count);
        Assert.All(settings.Reads, key => Assert.Contains(key, new[]
        {
            Connection, "Super.AppInsights.ClientSecret", "Super.OpenTelemetry.Headers", "Super.OpenTelemetry.ApiKey", "Super.Siem.Splunk.Token",
            "Super.Siem.Sentinel.ClientSecret", "Super.Siem.Sentinel.CertificatePassword",
            "Super.Audit.Trail.Azure.ClientSecret", "Super.Audit.Trail.Azure.CertificatePassword",
            "Super.Audit.Trail.Aws.SecretAccessKey", "Super.Audit.Trail.Aws.SessionToken",
            SuperExtensionsSettingKeys.ProxyPassword, SuperExtensionsSettingKeys.RedactionHmacKey,
            "Super.Orchestrator.ClientSecret", "Super.Orchestrator.PersonalAccessToken"
        }));
        var broken = new ObservedReader(new() { [SuperExtensionsSettingKeys.ProxyPassword] = "synthetic" }, Connection);
        Assert.True(AnalyzerSettings.HasStoredValue(broken));
    }

    [Fact]
    public void DisabledCaptureReadsNoPoliciesAndOutputCaptureAloneNeverOptsIn()
    {
        static bool UnexpectedRead() => throw new InvalidOperationException("Capture disabled.");
        Assert.False(AnalyzerSettings.CaptureNeedsReview(null, UnexpectedRead));
        var reader = new ObservedReader(new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = true });
        Assert.False(AnalyzerSettings.CaptureNeedsReview(reader, UnexpectedRead));
        Assert.All(reader.Reads, key => Assert.True(key is Capture or TraceCapture));

        var disabled = new ObservedReader(new() { [Capture] = true, [Enabled] = "false" });
        Assert.False(AnalyzerSettings.CaptureNeedsReview(disabled, UnexpectedRead));
        Assert.All(disabled.Reads, key => Assert.True(key is Capture or Enabled or TraceCapture));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ArgumentsOnSpansNeedTheSameReview(bool enabled, bool expected)
    {
        // The other sink's switches do not matter.
        var reader = new DictionarySettingsReader(new()
        {
            [TraceCapture] = true, ["Super.OpenTelemetry.Enabled"] = enabled, [Enabled] = false
        });
        Assert.Equal(expected, AnalyzerSettings.CaptureNeedsReview(reader, () => false));
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("[]", """{"allowListOnly":false}""", true)]
    [InlineData("", """{"properties":["Text"]}""", true)]
    [InlineData(Restrict, "", false)]
    [InlineData("""[{"displayName":"*","level":"Off"}]""", "", false)]
    [InlineData("[]", """{"allowListOnly":true}""", false)]
    [InlineData("asset:rules", "asset:policy", true)]
    [InlineData("""[{"arguments":["Text"]}]""", "", true)]
    [InlineData("", """{"allowListOnly":"true"}""", true)]
    [InlineData("", "{unparseable", true)]
    [InlineData("", "[]", true)]
    public void OnlyAnObservableArgumentRestrictionClearsTheBroadCaptureWarning(string rules, string policy, bool expected)
    {
        var reader = new ObservedReader(new()
        {
            [Capture] = "True",
            [Rules] = rules,
            [Policy] = policy,
            [SuperExtensionsSettingKeys.SensitiveNames] = "Text",
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = "Example.Observer"
        });
        Assert.Equal(expected, AnalyzerSettings.CaptureNeedsReview(reader, () => false));
        Assert.All(reader.Reads, key => Assert.True(key is Capture or Enabled or Rules or Policy));
    }

    [Fact]
    public void SensitiveActivityRequiresReviewEvenWithAnAllowList()
    {
        var reader = new ObservedReader(new() { [Capture] = true, [Rules] = Restrict, [Policy] = """{"allowListOnly":true}""" });
        Assert.True(AnalyzerSettings.CaptureNeedsReview(reader, () => true));
        Assert.DoesNotContain(Rules, reader.Reads);
        Assert.DoesNotContain(Policy, reader.Reads);
        Assert.False(AnalyzerSettings.CaptureNeedsReview(reader, () => false));
        Assert.DoesNotContain(Policy, reader.Reads);
        Assert.True(AnalyzerSettings.CaptureNeedsReview(new ObservedReader(new() { [Capture] = true }, Policy), () => false));
    }

    [Theory]
    [InlineData("UiPath.Core.Activities.GetRobotCredential, UiPath.System.Activities, Version=24.0.0.0")]
    [InlineData("UiPath.Core.Activities.SetCredential")]
    [InlineData("UiPath.Core.Activities.GetSecret")]
    [InlineData("UiPath.Core.Activities.SetSecret")]
    [InlineData("UiPath.Credentials.Activities.GetSecureCredential")]
    [InlineData("UiPath.Credentials.Activities.RequestCredential")]
    [InlineData("UiPath.Credentials.Activities.AddCredential")]
    [InlineData("UiPath.Credentials.Activities.DeleteCredential")]
    [InlineData("UiPath.Credentials.Activities.GetCredential")]
    [InlineData("UiPath.Activities.System.GetUsernamePasswordX, UiPath.System.Activities, Version=26.12.0.0")]
    public void CredentialTypeAloneIsSufficient(string type)
    {
        var activity = For<IActivityModel>((member, _) =>
            member == "get_Type" ? type : throw new InvalidOperationException("Unexpected member access."));
        Assert.True(AnalyzerSettings.IsSensitive(activity));
    }

    [Theory]
    [InlineData("True", true)]
    [InlineData("False", false)]
    [InlineData("isPrivate", false)]
    public void ChecksThePrivateFlagWithoutReadingUnrelatedExpressions(string expression, bool expected)
    {
        bool readOtherValue = false;
        var properties = new[] { Property("Password"), Property("Private") };
        var activity = For<IActivityModel>((member, _) => member switch
        {
            "get_Type" => "Contoso.GetRobotCredential",
            "get_DisplayName" => "Read data",
            "get_Properties" => properties,
            "get_InternalProperties" => Array.Empty<IPropertyModel>(),
            "get_Arguments" or "get_InternalArguments" => Array.Empty<IArgumentModel>(),
            _ => throw new NotSupportedException(member)
        });
        Assert.Equal(expected, AnalyzerSettings.IsSensitive(activity));
        Assert.False(readOtherValue);

        IPropertyModel Property(string name) => For<IPropertyModel>((member, _) =>
        {
            if (member == "get_DisplayName") return name;
            if (name != "Private") readOtherValue = true;
            return member == "get_DefinedExpression" ? expression : throw new NotSupportedException(member);
        });
    }

    private sealed class ObservedReader(Dictionary<string, object> values, string? unreadable = null) : IActivitiesSettingsReader
    {
        private readonly DictionarySettingsReader _reader = new(values);
        internal List<string> Reads { get; } = [];

        public bool TryGetValue<T>(string key, out T value)
        {
            Reads.Add(key);
            if (key == unreadable) throw new InvalidOperationException("synthetic private diagnostics");
            return _reader.TryGetValue(key, out value);
        }
    }
}
