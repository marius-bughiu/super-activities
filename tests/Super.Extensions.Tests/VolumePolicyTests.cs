using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class VolumePolicyTests
{
    private const string Key = SuperExtensionsSettingKeys.VolumePolicy;
    private const string Sequence = "System.Activities.Statements.Sequence";

    [Fact]
    public void MissingSettingsUseSharedDefaults()
    {
        var defaults = VolumePolicy.Default;
        Assert.Same(defaults, VolumePolicy.Read(null));
        Assert.Same(defaults, VolumePolicy.Read(new DictionarySettingsReader(new())));
        Assert.Same(defaults, VolumePolicy.Read(Reader("  ")));
        Assert.False(defaults.Invalid);
        Assert.False(defaults.Immediate);
        Assert.Equal(ActivityTelemetryLevel.Inherit, defaults.DefaultLevel);
        Assert.Null(defaults.MaxDepth);
        Assert.Equal(0, defaults.MinDurationMs);
        Assert.Equal(0, defaults.SuccessPercent);
        Assert.Equal(10, defaults.Slowest);
        Assert.Equal(30_000, defaults.SlowRunMs);
        Assert.Equal(4096, defaults.BufferEvents);
        Assert.Equal(8_388_608, defaults.BufferBytes);
        Assert.Equal(10_000, defaults.PerJob);
        Assert.Equal(5000, defaults.PerMinute);
        Assert.Equal(60_000, defaults.FlushIntervalMs);
        Assert.Equal(0, defaults.FallbackPercent);
        Assert.True(defaults.Allows(Sequence, true, null, null, false));
        Assert.False(defaults.Allows(Sequence, false, null, null, false));
        Assert.True(defaults.Allows(Sequence, false, null, null, true));
        Assert.True(defaults.Allows("MyLibrary.Sequence", false, null, null, false));
    }

    [Fact]
    public void FullTypeGlobsAreOrdinalAndAnExplicitExclusionWins()
    {
        var policy = VolumePolicy.Parse("""
            {"include":["Company.*","Other.Read?"],"exclude":["Company.Internal.*","Other.Read1"]}
            """);
        Assert.True(policy.Allows("Company.Tasks.Send", false, null, null, false));
        Assert.False(policy.Allows("company.Tasks.Send", false, null, null, false));
        Assert.False(policy.Allows("Company.Internal.Send", true, null, null, false));
        Assert.False(policy.Allows("Other.Read1", false, null, null, false));
        Assert.True(policy.Allows("Other.Read2", true, null, null, false));
        Assert.False(policy.Allows("Other.Read22", true, null, null, false));
        Assert.False(policy.Allows("Other.Read22", false, null, null, false));
        Assert.False(policy.Allows(Sequence, true, null, null, false));
        Assert.True(policy.Allows("Company.Internal.Send", false, null, null, true));
        Assert.True(policy.Allows("Outside.Type", true, null, null, true));
    }

    [Theory]
    [InlineData("System.Activities.Statements.ForEach`1", true)]
    [InlineData("System.Activities.Statements.For*`1", true)]
    [InlineData("System.Activities.Statements.ForEach`1[[System.Int32*", true)]
    [InlineData("System.Activities.Statements.ForEach`1[[System.String*", false)]
    [InlineData("System.Activities.Statements.ForEach", false)]
    [InlineData("System.Activities.Statements.ForEach`2", false)]
    public void APatternMatchesAGenericActivityWithOrWithoutItsTypeArguments(string pattern, bool matches)
    {
        string type = typeof(System.Activities.Statements.ForEach<int>).FullName!;
        Assert.Equal(!matches, VolumePolicy.Parse($$"""{"exclude":["{{pattern}}"]}""").Allows(type, false, null, null, false));
        Assert.Equal(matches, VolumePolicy.Parse($$"""{"include":["{{pattern}}"]}""").Allows(type, false, null, null, false));
    }

    [Fact]
    public void ExplicitExclusionsReplaceTheImplicitNestedSequenceRule()
    {
        var unrestricted = VolumePolicy.Parse("""{"include":[],"exclude":[]}""");
        Assert.True(unrestricted.Allows(Sequence, false, null, null, false));
        var explicitRule = VolumePolicy.Parse("""{"exclude":["System.Activities.*"]}""");
        Assert.False(explicitRule.Allows(Sequence, true, null, null, false));
        Assert.False(VolumePolicy.Parse("{}").Allows(Sequence, false, null, null, false));
    }

    [Fact]
    public void ActiveDepthAndDurationFiltersRequireKnownValuesExceptForRootAndFaults()
    {
        var policy = VolumePolicy.Parse("""{"maxDepth":2,"minDurationMs":15}""");
        var threshold = TimeSpan.FromMilliseconds(15);
        Assert.True(policy.Allows("Step", false, 2, threshold, false));
        Assert.False(policy.Allows("Step", false, 2, threshold - TimeSpan.FromTicks(1), false));
        Assert.False(policy.Allows("Step", false, 3, threshold, false));
        Assert.False(policy.Allows("Step", false, 1, null, false));
        Assert.False(policy.Allows("Step", false, null, threshold, false));
        Assert.True(policy.Allows("Step", true, null, null, false));
        Assert.True(policy.Allows("Step", false, null, null, true));
    }

    [Theory]
    [InlineData("Inherit", ActivityTelemetryLevel.Inherit)]
    [InlineData("Off", ActivityTelemetryLevel.Off)]
    [InlineData("Summary", ActivityTelemetryLevel.Summary)]
    [InlineData("Errors", ActivityTelemetryLevel.Errors)]
    [InlineData("Span", ActivityTelemetryLevel.Span)]
    [InlineData("Span+Arguments", ActivityTelemetryLevel.SpanWithArguments)]
    public void DefaultLevelUsesTheActivityRuleVocabulary(string value, ActivityTelemetryLevel level) =>
        Assert.Equal(level, VolumePolicy.Parse($$"""{"defaultLevel":"{{value}}"}""").DefaultLevel);

    [Fact]
    public void AssetBindingAndProcessOverrideUseTheSharedResolver()
    {
        var reader = Reader("asset:Budget");
        var run = new RunConfiguration(reader, environment: _ => null, machine: () => new Dictionary<string, string>(),
            inputs: new() { ["Budget"] = """
                {"maxDepth":3,"minDurationMs":20,"successPercent":75,"slowest":2,"slowRunMs":0,
                 "bufferEvents":8,"bufferBytes":4096,"perJob":120,"perMinute":15,"flushIntervalMs":500,"fallbackPercent":7}
                """ });
        var policy = VolumePolicy.Read(run);
        Assert.False(policy.Invalid);
        Assert.False(policy.Immediate);
        Assert.Equal(3, policy.MaxDepth);
        Assert.Equal(20, policy.MinDurationMs);
        Assert.Equal(75, policy.SuccessPercent);
        Assert.Equal(2, policy.Slowest);
        Assert.Equal(0, policy.SlowRunMs);
        Assert.Equal(8, policy.BufferEvents);
        Assert.Equal(4096, policy.BufferBytes);
        Assert.Equal(120, policy.PerJob);
        Assert.Equal(15, policy.PerMinute);
        Assert.Equal(500, policy.FlushIntervalMs);
        Assert.Equal(7, policy.FallbackPercent);
        var full = new RunConfiguration(reader, machine: () => new Dictionary<string, string>(),
            environment: name => name == "SUPER_EXTENSIONS_VOLUME_POLICY" ? """{"successPercent":100}""" : null);
        Assert.True(VolumePolicy.Read(full).Immediate);
        full.EnsureValid();

        var missing = new RunConfiguration(reader, environment: _ => null, machine: () => new Dictionary<string, string>());
        Assert.True(VolumePolicy.Read(missing).Invalid);
        Assert.Throws<ConfigurationFailure>(missing.EnsureValid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BadSettingsSuppressEvenFaultsAndLogOneSanitizedWarning(bool throws)
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        IActivitiesSettingsReader settings = throws ? new BrokenReader() : Reader("""{"private-text":1}""");
        using var scope = new RuntimeScope(host, settings);
        for (int i = 0; i < 2; i++)
        {
            var policy = VolumePolicy.Read(settings);
            Assert.True(policy.Invalid);
            Assert.False(policy.Immediate);
            Assert.False(policy.Allows("Step", true, 0, TimeSpan.Zero, true));
        }
        var warning = Assert.Single(((RecordingExecutorRuntime)host).Entries);
        Assert.Equal(TraceEventType.Warning, warning.Level);
        Assert.Contains("Volume policy", warning.Message);
        Assert.DoesNotContain("private-text", warning.Message);
    }

    [Fact]
    public void InvalidJsonWarnsTheOwningRobotWithoutFailingTheBinding()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var run = new RunConfiguration(Reader("private-text"), host,
            environment: _ => null, machine: () => new Dictionary<string, string>());
        Assert.True(VolumePolicy.Read(run).Invalid);
        Assert.True(VolumePolicy.Read(run).Invalid);
        run.EnsureValid();
        var entries = ((RecordingExecutorRuntime)host).Entries;
        Assert.Single(entries, entry => entry.Level == TraceEventType.Warning);
        Assert.All(entries, entry => Assert.DoesNotContain("private-text", entry.Message));
    }

    [Fact]
    public void StudioValidatesPoliciesAndNamedAssets()
    {
        var service = new StubSettingsService();
        SuperExtensionsDesignRegistration.Register(service);
        var editor = Assert.Single(service.Settings.OfType<SingleValueEditorDescription<string>>(), item => item.Key == Key);
        Assert.Equal("Volume policy", editor.Label);
        Assert.Equal(string.Empty, editor.DefaultValue);
        Assert.Empty(editor.Validate(""));
        Assert.Empty(editor.Validate("asset:Budget"));
        Assert.Empty(editor.Validate("""{"slowest":2}"""));
        Assert.NotEmpty(editor.Validate("asset:  "));
        Assert.NotEmpty(editor.Validate("""{"slowest":-1}"""));
    }

    [Theory]
    [InlineData("maxDepth", 0, 1024)]
    [InlineData("minDurationMs", 0, 86_400_000)]
    [InlineData("successPercent", 0, 100)]
    [InlineData("slowest", 0, 4096)]
    [InlineData("slowRunMs", 0, 86_400_000)]
    [InlineData("bufferEvents", 1, 65_536)]
    [InlineData("bufferBytes", 1, 67_108_864)]
    [InlineData("perJob", 1, 1_000_000)]
    [InlineData("perMinute", 1, 1_000_000)]
    [InlineData("flushIntervalMs", 1, 86_400_000)]
    [InlineData("fallbackPercent", 0, 100)]
    public void NumericBoundsAreInclusive(string key, int min, int max)
    {
        string Check(int number) => VolumePolicy.Validate($$"""{"{{key}}":{{number}}}""");
        Assert.Empty(Check(min));
        Assert.Empty(Check(max));
        Assert.NotEmpty(Check(min - 1));
        Assert.NotEmpty(Check(max + 1));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("[]")]
    [InlineData("""{"defaultLevel":"span"}""")]
    [InlineData("""{"defaultLevel":0}""")]
    [InlineData("""{"SuccessPercent":50}""")]
    [InlineData("""{"slowest":1,"slowest":2}""")]
    [InlineData("""{"perJob":1.5}""")]
    [InlineData("""{"bufferBytes":"16"}""")]
    [InlineData("""{"include":"*"}""")]
    [InlineData("""{"include":[null]}""")]
    [InlineData("""{"exclude":[" "]}""")]
    public void StudioAndRuntimeRejectInvalidPolicies(string value)
    {
        Assert.NotEmpty(VolumePolicy.Validate(value));
        Assert.True(VolumePolicy.Read(Reader(value)).Invalid);
    }

    [Fact]
    public void SizeLimitsBoundTheCostOfMatching()
    {
        static string Include(int count, int width) =>
            JsonSerializer.Serialize(new { include = Enumerable.Repeat(new string('x', width), count) });
        Assert.Empty(VolumePolicy.Validate(Include(64, 1)));
        Assert.Empty(VolumePolicy.Validate(Include(1, 512)));
        Assert.NotEmpty(VolumePolicy.Validate(Include(65, 1)));
        Assert.NotEmpty(VolumePolicy.Validate(Include(1, 513)));
        Assert.NotEmpty(VolumePolicy.Validate(Include(64, 512)));
    }

    private static DictionarySettingsReader Reader(string json) => new(new() { [Key] = json });

    private sealed class BrokenReader : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value) => throw new InvalidOperationException("private-text");
    }
}
