using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Super.Shared;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using static UiPath.Robot.Activities.Api.ExecutorFeatureKeys;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001 // The source of a value is experimental.
/// <summary>Where a run gets its policy from, which one it trusts and what it does without one.</summary>
public sealed class CentralPolicyTests : IDisposable
{
    private const string Capture = "Super.Extensions.CaptureOutputArguments";
    private const string Mode = "Super.Policy.FailMode", Grace = "Super.Policy.GraceHours", Id = "Super.Policy.Id";
    private static readonly Dictionary<string, object> Rules = new() { [Capture] = false };
    private readonly PolicyFixture _fixture = new();
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();

    public void Dispose() => _fixture.Dispose();

    private Dictionary<string, string> Machine => _fixture.Machine;
    // Without the lines that name the source of each setting.
    private List<string> Log => [.. ((RecordingExecutorRuntime)(object)_runtime).Messages.Where(line => line.Contains("[SUPER-D"))];

    private RunConfiguration Run(Dictionary<string, object>? project = null, IExecutorRuntime? runtime = null) =>
        new(new DictionarySettingsReader(project ?? new() { [Capture] = "true" }), runtime ?? _runtime, environment: _ => null, machine: () => Machine);

    private static (long? Version, string? Kind, string? Reason, bool Blocks) State(RunConfiguration run) =>
        (run.Central.Rules?.Stamp.Version, run.Central.Kind, run.Central.Reason, run.Central.Blocks);

    [Fact]
    public void WithoutOperatorSettingsNothingIsReadAndNothingChanges()
    {
        _fixture.Publish(Rules);
        var project = Machine.ToDictionary(item => item.Key, item => (object)item.Value);
        project[Capture] = "true";
        // Neither the project nor an input of Super Initialize can name a policy or a key.
        var run = new RunConfiguration(new DictionarySettingsReader(project), _runtime, new(Machine), environment: _ => null,
            machine: () => new Dictionary<string, string>());
        Assert.Same(CentralPolicy.None, run.Central);
        Assert.Equal(("true", ConfigurationSource.Project), Read(run));
        Assert.False(_fixture.Cache.Exists);
        Assert.Empty(Log);
    }

    private static (string?, ConfigurationSource?) Read(RunConfiguration run, string key = Capture) =>
        run.Resolve(key) is { } value ? (value.GetValue(), value.Source) : default;

    [Fact]
    public void ThePolicyStandsAboveEverySourceAndLogsEachOverrideOnce()
    {
        _fixture.Publish(new Dictionary<string, object>
        {
            [Capture] = false, ["Super.Siem.Enabled"] = true, ["Super.Extensions.CaptureLevelLimit"] = "Errors",
            ["Super.Extensions.MaxValueLength"] = 100, ["Super.AppInsights.Enabled"] = true
        });
        Machine[Capture] = "true";
        Machine["Super.Extensions.CaptureLevelLimit"] = "Span";
        var run = new RunConfiguration(new DictionarySettingsReader(new() { ["Super.Extensions.MaxValueLength"] = "700" }), _runtime,
            new() { ["Super.AppInsights.Enabled"] = "false" }, machine: () => Machine,
            environment: name => name is "SUPER_SIEM_ENABLED" ? "false" : null);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(("false", ConfigurationSource.Policy), Read(run));
            Assert.Equal("true", run.ResolveOperator("Super.Siem.Enabled"));
            Assert.Equal("Errors", run.ResolveMachine("Super.Extensions.CaptureLevelLimit"));
            Assert.Equal(("100", ConfigurationSource.Policy), Read(run, "Super.Extensions.MaxValueLength"));
            Assert.Equal(("true", ConfigurationSource.Policy), Read(run, "Super.AppInsights.Enabled"));
        }
        var lines = Log.Where(line => line.Contains("SUPER-D038")).ToArray();
        Assert.Equal(["Super.AppInsights.Enabled from Workflow.", "Super.Extensions.CaptureLevelLimit from Machine.", $"{Capture} from Machine.",
            "Super.Extensions.MaxValueLength from Project.", "Super.Siem.Enabled from Environment."],
            lines.Select(line => line[(line.IndexOf("overrides ") + 10)..line.IndexOf(" [")]).Order(StringComparer.Ordinal));
        Assert.All(lines, line => Assert.Contains("central version 1", line));
        Assert.DoesNotContain(lines, line => line.Contains("700"));
    }

    // Super keeps a value that is stricter than the policy.
    [Fact]
    public void AStricterProjectKeepsItsOwnValueAndSource()
    {
        _fixture.Publish(new Dictionary<string, object> { ["Super.Extensions.MaxValueLength"] = 100, [Capture] = false });
        var run = Run(new() { ["Super.Extensions.MaxValueLength"] = "20", [Capture] = "false" });
        Assert.Equal(("20", ConfigurationSource.Project), Read(run, "Super.Extensions.MaxValueLength"));
        Assert.Equal(("false", ConfigurationSource.Project), Read(run));
        Assert.DoesNotContain(Log, line => line.Contains("SUPER-D038"));
    }

    [Theory]
    [InlineData("tampered", "bad_signature")]
    [InlineData("other key", "unknown_key")]
    [InlineData("text", "malformed")]
    [InlineData("payload", "invalid_policy")]
    [InlineData("expired", "expired")]
    public void ARejectedPolicyFollowsTheFailMode(string problem, string reason)
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parts = _fixture.Sign(PolicyFixture.Payload(Rules)).Split('.');
        string next = _fixture.Sign(PolicyFixture.Payload(Rules, version: 9)).Split('.')[1];
        _fixture.Write(problem switch
        {
            "tampered" => $"{parts[0]}.{next}.{parts[2]}",
            "other key" => _fixture.Sign(PolicyFixture.Payload(Rules), other),
            "text" => "secret-looking text",
            "payload" => _fixture.Sign("""{"schemaVersion":1}"""),
            _ => _fixture.Sign(PolicyFixture.Payload(Rules, notAfter: "2020-01-01T00:00:00Z"))
        });
        Assert.Equal((null, CentralPolicy.RejectedKind, reason, false), State(Run()));
        var warning = Assert.Single(Log);
        Assert.Contains($"SUPER-D036", warning);
        Assert.Contains($"({reason})", warning);
        Assert.Contains("continues without a policy", warning);
        Assert.DoesNotContain("secret-looking", warning);

        Machine[Mode] = "Closed";
        var strict = Run();
        Assert.Equal((null, CentralPolicy.RejectedKind, reason, true), State(strict));
        Assert.True(strict.IsDisabled(typeof(RecordingExtension)));
        Assert.True(strict.FailJob());
    }

    [Fact]
    public void AfterARejectionTheLastValidPolicyAppliesOnlyInTheOpenMode()
    {
        _fixture.Publish(Rules, version: 3);
        Assert.Equal((3, null, null, false), State(Run()));
        _fixture.Write("replaced");
        Assert.Equal((3, CentralPolicy.RejectedKind, "malformed", false), State(Run()));
        Assert.Contains(Log, line => line.Contains("SUPER-D036") && line.Contains("cached policy central version 3 applies"));
        Machine[Mode] = "Closed";
        Assert.Equal((null, CentralPolicy.RejectedKind, "malformed", true), State(Run()));
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Closed")]
    [InlineData("Strict")] // Nobody knows this word, so it is the strict mode.
    public void AnUnreachableStoreUsesTheCacheForTheGracePeriod(string mode)
    {
        Machine[Mode] = mode;
        _fixture.Publish(Rules, version: 3);
        Assert.Equal((3, null, null, false), State(Run()));
        File.Delete(_fixture.File);
        Assert.Equal((3, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
        _fixture.Age(TimeSpan.FromHours(71));
        Assert.Equal((3, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
        _fixture.Age(TimeSpan.FromHours(2));
        Assert.Equal((null, CentralPolicy.UnavailableKind, "unreachable", mode != "Open"), State(Run()));
        // The next successful read starts a new period.
        _fixture.Publish(Rules, version: 3);
        Assert.Equal((3, null, null, false), State(Run()));
        Machine[Grace] = "0";
        File.Delete(_fixture.File);
        Assert.Equal((null, CentralPolicy.UnavailableKind, "unreachable", mode != "Open"), State(Run()));
    }

    [Fact]
    public void ARecentCopySavesTheReadAndAClockThatWentBackDoesNot()
    {
        Machine["Super.Policy.MaxAgeMinutes"] = "15";
        _fixture.Publish(Rules, version: 1);
        Assert.Equal((1, null, null, false), State(Run()));
        _fixture.Publish(Rules, version: 2);
        Assert.Equal((1, null, null, false), State(Run()));
        _fixture.Age(TimeSpan.FromMinutes(16));
        Assert.Equal((2, null, null, false), State(Run()));
        _fixture.Age(-TimeSpan.FromDays(400));
        File.Delete(_fixture.File);
        Assert.Equal((null, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
    }

    // A machine that resumes with a wrong date must not hide the copies that it saves later.
    [Fact]
    public void ACopyFromAClockThatWasAheadGivesWayToALaterRead()
    {
        Machine[Mode] = "Closed";
        _fixture.Publish(Rules, version: 3);
        Assert.Equal((3, null, null, false), State(Run()));
        _fixture.Age(-TimeSpan.FromDays(400));
        // Its version still counts.
        _fixture.Publish(Rules, version: 2);
        Assert.Equal((null, CentralPolicy.RejectedKind, "old_version", true), State(Run()));
        _fixture.Publish(Rules, version: 3);
        Assert.Equal((3, null, null, false), State(Run()));
        Assert.Single(Assert.Single(_fixture.Cache.GetDirectories()).GetFiles());
        File.Delete(_fixture.File);
        Assert.Equal((3, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
    }

    [Fact]
    public void ACurrentCopyCountsBeforeOneFromTheFuture()
    {
        _fixture.Publish(Rules, version: 3);
        Assert.Equal((3, null, null, false), State(Run()));
        // Another job could not delete it.
        PrivateFiles.Policy.Publish(Assert.Single(_fixture.Cache.GetDirectories()).FullName, File.ReadAllBytes(_fixture.File), 8, 3650, DateTime.UtcNow.AddDays(400));
        File.Delete(_fixture.File);
        Assert.Equal((3, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
    }

    // The answer of the store is older than what another job saved while this one waited for it.
    [Fact]
    public async Task ASlowReadNeverReplacesALaterVersionOfAnotherJob()
    {
        string first = _fixture.Sign(PolicyFixture.Payload(Rules)), second = _fixture.Sign(PolicyFixture.Payload(Rules, version: 2));
        string Asset(string document) => JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["@odata.count"] = 1,
            ["value"] = new[] { new { Id = 4, Name = "SuperPolicy", ValueType = "Text", ValueScope = "Global", StringValue = document } }
        });
        var responses = new OutboundTestServer.Replies([(200, Asset(first)), (200, Asset(first)), (200, Asset(_fixture.Sign(PolicyFixture.Payload(new { }, version: 3))))]);
        await using var server = new OutboundTestServer { Reply = (stream, headers, token) => responses.Send(stream, headers, token) };
        var robot = OrchestratorRobot.Create(AccessProvider, AccessProviderV3);
        robot.Provider.Resource = () => Task.FromResult(server.Endpoint.AbsoluteUri);
        Machine["Super.Policy.Source"] = "asset:SuperPolicy";
        Machine["Super.Policy.Folder"] = "71";
        Machine[SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new { caBundle = server.Bundle, proxyMode = "none" });
        Assert.Equal((1, null, null, false), State(Run(runtime: (IExecutorRuntime)(object)robot)));

        var cache = new PolicyCache(PolicyOptions.Read(name => Machine.GetValueOrDefault("Super.Policy." + name), out _, out _)!);
        robot.Provider.Resource = () =>
        {
            Assert.True(cache.Save(second));
            return Task.FromResult(server.Endpoint.AbsoluteUri);
        };
        Assert.Equal((2, null, null, false), State(Run(runtime: (IExecutorRuntime)(object)robot)));
        // Jobs that checked just before that save can still write their older copies.
        for (int i = 0; i < 6; i++) Assert.True(cache.Save(first));
        Assert.Equal(2, cache.Newest(DateTime.UtcNow)!.Value.Policy.Stamp.Version);
        Assert.Equal(4, Assert.Single(_fixture.Cache.GetDirectories()).GetFiles().Length);

        // Another job reads version 3 first, and this one gets the same version with other rules.
        robot.Provider.Resource = () =>
        {
            Assert.True(cache.Save(_fixture.Sign(PolicyFixture.Payload(Rules, version: 3))));
            return Task.FromResult(server.Endpoint.AbsoluteUri);
        };
        var conflict = Run(runtime: (IExecutorRuntime)(object)robot);
        Assert.Equal((3, CentralPolicy.RejectedKind, "old_version", false), State(conflict));
        Assert.Equal(cache.Newest(DateTime.UtcNow)!.Value.Policy.Stamp.Sha256, conflict.Central.Rules!.Stamp.Sha256);
    }

    [Theory]
    [InlineData("Open", 1)]
    [InlineData("Closed", null)]
    public void APolicyThatIsTooLargeIsNoOutage(string mode, int? version)
    {
        _fixture.Publish(Rules);
        Assert.Equal((1, null, null, false), State(Run()));
        Machine[Mode] = mode;
        _fixture.Write(new string('a', SignedDocument.MaxLength + 1));
        Assert.Equal((version, CentralPolicy.RejectedKind, "too_large", version == null), State(Run()));
    }

    [Fact]
    public void ManyJobsThatSaveAtTheSameTimeKeepTheHighestVersion()
    {
        var options = PolicyOptions.Read(name => Machine.GetValueOrDefault("Super.Policy." + name), out _, out _)!;
        var documents = Enumerable.Range(1, 8).Select(version => _fixture.Sign(PolicyFixture.Payload(Rules, version))).ToArray();
        System.Threading.Tasks.Parallel.For(0, 64, i => new PolicyCache(options).Save(documents[(i * 5) % 8]));
        Assert.Equal(8, new PolicyCache(options).Newest(DateTime.UtcNow)!.Value.Policy.Stamp.Version);
    }

    [Fact]
    public void AnOlderOrReusedVersionAndAnotherPolicyAreRejected()
    {
        _fixture.Publish(Rules, version: 5);
        Assert.Equal((5, null, null, false), State(Run()));
        _fixture.Publish(Rules, version: 4);
        Assert.Equal((5, CentralPolicy.RejectedKind, "old_version", false), State(Run()));
        // Even after the grace period, the Robot remembers the version.
        _fixture.Age(TimeSpan.FromDays(30));
        Assert.Equal((null, CentralPolicy.RejectedKind, "old_version", false), State(Run()));
        _fixture.Publish(new Dictionary<string, object>(), version: 5);
        Assert.Equal((null, CentralPolicy.RejectedKind, "old_version", false), State(Run()));
        _fixture.Publish(Rules, version: 6, id: "other");
        Assert.Equal((null, CentralPolicy.RejectedKind, "wrong_id", false), State(Run()));
        // An operator changes the policy on purpose by naming it. Its versions start anew.
        Machine[Id] = "other";
        _fixture.Publish(Rules, version: 1, id: "other");
        Assert.Equal((1, null, null, false), State(Run()));
        _fixture.Publish(Rules, version: 7);
        Assert.Equal((1, CentralPolicy.RejectedKind, "wrong_id", false), State(Run()));
    }

    [Fact]
    public void TheCacheIsVerifiedAgainAndAForgedFileDoesNotCount()
    {
        _fixture.Publish(Rules, version: 2);
        Assert.Equal((2, null, null, false), State(Run()));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var folder = Assert.Single(_fixture.Cache.GetDirectories());
        var kept = Assert.Single(folder.GetFiles());
        // A higher version with a foreign key in the newest file.
        PrivateFiles.Policy.Publish(folder.FullName, System.Text.Encoding.UTF8.GetBytes(
            _fixture.Sign(PolicyFixture.Payload(new { }, version: 9), other)), 8, 30, DateTime.UtcNow.AddSeconds(1));
        File.Delete(_fixture.File);
        Assert.Equal((2, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
        File.WriteAllText(kept.FullName, "changed");
        Assert.Equal((null, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
        // A key that the operator removed no longer vouches for its cached policies.
        _fixture.Publish(Rules, version: 2);
        Assert.Equal((2, null, null, false), State(Run()));
        File.Delete(_fixture.File);
        Machine["Super.Policy.Keys"] = SignedDocument.PinOf(other);
        Assert.Equal((null, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
    }

    [Fact]
    public void SeveralKeysAllowARotation()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Machine["Super.Policy.Keys"] += ", " + SignedDocument.PinOf(next).ToUpperInvariant();
        _fixture.Publish(Rules, version: 1);
        Assert.Equal((1, null, null, false), State(Run()));
        _fixture.Write(_fixture.Sign(PolicyFixture.Payload(Rules, version: 2), next));
        Assert.Equal((2, null, null, false), State(Run()));
    }

    [Theory]
    [InlineData("Super.Policy.Source", null)]
    [InlineData("Super.Policy.Source", "file:relative/policy.jws")]
    [InlineData("Super.Policy.Source", "https://example.test/policy")]
    [InlineData("Super.Policy.Source", "bucket:name")]
    [InlineData("Super.Policy.Source", "asset:SuperPolicy")] // Its folder is missing.
    [InlineData("Super.Policy.Keys", null)]
    [InlineData("Super.Policy.Keys", "abc")]
    [InlineData("Super.Policy.GraceHours", "-1")]
    [InlineData("Super.Policy.MaxAgeMinutes", "soon")]
    [InlineData("Super.Policy.Id", "not an id")]
    public void WrongOperatorSettingsAreNoSilentSuccess(string key, string? value)
    {
        _fixture.Publish(Rules);
        if (value == null) Machine.Remove(key);
        else Machine[key] = value;
        Assert.Equal((null, CentralPolicy.UnavailableKind, "configuration", false), State(Run()));
        Machine[Mode] = "Closed";
        Assert.Equal((null, CentralPolicy.UnavailableKind, "configuration", true), State(Run()));
        if (value != null) Assert.All(Log, line => Assert.DoesNotContain(value, line));
    }

    [Fact]
    public void AMachineFileWithAPolicyDecidesAloneBecauseAWorkflowCanChangeTheEnvironment()
    {
        _fixture.Publish(Rules);
        Machine[Mode] = "Closed";
        var hostile = new RunConfiguration(null, _runtime, machine: () => Machine, environment: name => name switch
        {
            "SUPER_POLICY_FAIL_MODE" => "Open", "SUPER_POLICY_SOURCE" => "file:/nowhere", "SUPER_POLICY_KEYS" => new string('0', 64),
            "SUPER_POLICY_ID" => "none", _ => null
        });
        Assert.Equal((1, null, null, false), State(hostile));
        // Without such a file the environment is enough.
        var environment = Machine.ToDictionary(item => RunConfiguration.Variable(item.Key), item => item.Value);
        var run = new RunConfiguration(null, _runtime, machine: () => new Dictionary<string, string>(), environment: environment.GetValueOrDefault);
        Assert.Equal((1, null, null, false), State(run));
    }

    [Fact]
    public void EveryResolverOfAWorkflowSharesOneReadAndARobotGetsASecondChance()
    {
        var state = new RunConfigurationState();
        RunConfiguration Bind(IExecutorRuntime? runtime) => new(null, runtime, environment: _ => null, machine: () => Machine, state: state);
        var early = Bind(null).Central;
        Assert.Equal("unreachable", early.Reason);
        _fixture.Publish(Rules);
        Assert.Same(early, Bind(null).Central);
        var bound = Bind(_runtime).Central;
        Assert.Equal(1, bound.Rules!.Stamp.Version);
        Assert.Same(bound, Bind(_runtime).Copy(state).Central);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ARobotReadsThePolicyFromAnAssetOrABucket(bool asset, bool large)
    {
        string document = large ? new string('a', SignedDocument.MaxLength + 1) : _fixture.Sign(PolicyFixture.Payload(Rules, version: 8));
        var replies = new List<(int, string)>();
        OutboundTestServer.Replies? responses = null;
        await using var server = new OutboundTestServer { Reply = (stream, headers, token) => responses!.Send(stream, headers, token) };
        if (asset)
            replies.Add((200, JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["@odata.count"] = 1,
                ["value"] = new[] { new { Id = 4, Name = "SuperPolicy", ValueType = "Text", ValueScope = "Global", StringValue = document } }
            })));
        else
        {
            replies.Add((200, """{"@odata.count":1,"value":[{"Id":12,"Name":"governance"}]}"""));
            replies.Add((200, JsonSerializer.Serialize(new { Verb = "GET", Uri = $"{server.Endpoint}/blob?sig=private-signature" })));
            replies.Add((200, document));
        }
        replies.Add((503, "{}"));
        responses = new([.. replies]);
        var robot = OrchestratorRobot.Create(AccessProvider, AccessProviderV3);
        robot.Provider.Resource = () => Task.FromResult(server.Endpoint.AbsoluteUri);
        Machine["Super.Policy.Source"] = asset ? "asset:SuperPolicy" : "bucket:governance/super/policy.jws";
        Machine["Super.Policy.Folder"] = "71";
        Machine[SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new { caBundle = server.Bundle, proxyMode = "none" });

        if (large)
        {
            Assert.Equal((null, CentralPolicy.RejectedKind, "too_large", false), State(Run(runtime: (IExecutorRuntime)(object)robot)));
            return;
        }
        Assert.Equal((8, null, null, false), State(Run(runtime: (IExecutorRuntime)(object)robot)));
        Assert.Equal("Orchestrator", robot.Provider.ResourceScope);
        Assert.Contains(asset ? "GET /probe/odata/Assets?" : "GET /probe/odata/Buckets?", responses.Requests[0].Headers[0]);
        if (!asset)
        {
            Assert.Contains("GetReadUri?path=super%2Fpolicy.jws", responses.Requests[1].Headers[0]);
            Assert.DoesNotContain(responses.Requests[2].Headers, line => line.StartsWith("Authorization", StringComparison.OrdinalIgnoreCase));
        }
        // An older Robot without this access and a host without a Robot use the cached copy.
        Assert.Equal((8, CentralPolicy.UnavailableKind, "unreachable", false), State(Run()));
        Assert.Equal((8, CentralPolicy.UnavailableKind, "no_robot", false),
            State(new RunConfiguration(environment: _ => null, machine: () => Machine)));
        Assert.DoesNotContain(robot.Messages.Concat(Log), line => line.Contains("private-signature"));
    }

    [Fact]
    public void AStoreThatNeverAnswersCostsAFewSeconds()
    {
        var robot = OrchestratorRobot.Create(AccessProvider, AccessProviderV2);
        robot.Provider.Resource = () => new TaskCompletionSource<string>().Task;
        Machine["Super.Policy.Source"] = "asset:SuperPolicy";
        Machine["Super.Policy.Folder"] = "Shared";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal((null, CentralPolicy.UnavailableKind, "timeout", false), State(Run(runtime: (IExecutorRuntime)(object)robot)));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, CentralPolicy.Deadline + TimeSpan.FromSeconds(3));
        // Later workflows of the process do not wait again. Each one still reports the problem.
        watch.Restart();
        for (int i = 0; i < 3; i++)
            Assert.Equal((null, CentralPolicy.UnavailableKind, "timeout", false), State(Run(runtime: (IExecutorRuntime)(object)robot)));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Assert.Equal(4, robot.Messages.Count(line => line.Contains("SUPER-D036") && line.Contains("(timeout)")));
        // Another store is not affected, and a retry in the same workflow asks again.
        Machine["Super.Policy.Folder"] = "Other";
        robot.Provider.Resource = () => throw new InvalidOperationException();
        Assert.Equal("unreachable", Run(runtime: (IExecutorRuntime)(object)robot).Central.Reason);
        Machine["Super.Policy.Folder"] = "Shared";
        Assert.Equal("timeout", Run(runtime: (IExecutorRuntime)(object)robot).Central.Reason);
        var retry = new RunConfiguration(null, (IExecutorRuntime)(object)robot, environment: _ => null, machine: () => Machine, state: new() { RetryPolicy = true });
        Assert.Equal("unreachable", retry.Central.Reason);
    }

    // The policy sets drop, but the project asked for pseudonyms that need a key.
    [Theory]
    [InlineData(null, false)]
    [InlineData("AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA=", true)]
    public void AProjectWithoutItsHmacKeyStillWithholdsEverything(string? key, bool valid)
    {
        _fixture.Publish(new Dictionary<string, object> { [SuperExtensionsSettingKeys.RedactionPolicy] = new { mode = "drop" } });
        var run = new RunConfiguration(new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = "asset:Rules", [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Key"
        }), _runtime, provider: new Assets(new() { ["Rules"] = """{"id":"own","mode":"hmac"}""", ["Key"] = key }), environment: _ => null, machine: () => Machine);
        var redaction = ValueRedaction.FromSettings(run);
        Assert.Equal(!valid, run.Failed);
        Assert.Equal(valid ? "own" : "invalid", redaction.Id);
        Assert.Equal(valid ? "safe" : null, redaction.Redact("safe"));
    }

    private sealed class Assets(Dictionary<string, string?> values) : IConfigurationAssetProvider
    {
        public string? GetValue(string name) => values.GetValueOrDefault(name);
    }

    // The policy alone decides about a switch, so a project cannot stop it with a broken value.
    [Theory]
    [InlineData(Capture, "false")]
    [InlineData("Super.Siem.Enabled", "true")]
    public void ASwitchOfThePolicyNeedsNoReadableValueBelowIt(string key, string expected)
    {
        _fixture.Publish(new Dictionary<string, object> { [key] = bool.Parse(expected) });
        foreach (var broken in new[] { "asset:Missing", "asset:" })
        {
            var run = Run(new() { [key] = broken });
            Assert.Equal((expected, ConfigurationSource.Policy), Read(run, key));
            Assert.Equal(expected, run.ResolveOptional(key));
            Assert.False(run.Failed);
        }
        Assert.Equal(2, Log.Count(line => line.Contains("SUPER-D038") && line.Contains($"overrides {key}.")));
        Assert.DoesNotContain(Log, line => line.Contains("Missing"));
        // A list of the project can hold more than the policy knows, so nothing may pass without it.
        _fixture.Publish(new Dictionary<string, object> { ["Super.Extensions.SensitiveNames"] = new[] { "Iban" } }, version: 2);
        var names = Run(new() { ["Super.Extensions.SensitiveNames"] = "asset:Missing" });
        Assert.Throws<ConfigurationFailure>(() => names.Resolve("Super.Extensions.SensitiveNames"));
        Assert.True(names.Failed);
    }
}
