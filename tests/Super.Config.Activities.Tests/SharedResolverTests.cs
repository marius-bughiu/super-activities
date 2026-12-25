using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Net;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class SharedResolverTests
{
    private const string Key = "Orders.ProbeCount";
    private const string Rules = """{"Orders.ProbeCount":{"type":"Integer","required":true}}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkflowAndHostCallbackShareOneResolverAndPolicyDecision(bool initialize)
    {
        var observer = new Observer();
        var provider = new Provider();
        var count = new Variable<int>();
        var loaded = new Variable<LoadedConfiguration>();
        var source = new Variable<Dictionary<string, string>>();
        int value = 0;
        object? reader = null;
        var root = new Sequence
        {
            Variables = { count, loaded, source },
            Activities =
            {
                new LoadConfiguration
                {
                    Configuration = loaded, Provenance = source, Rules = Rules,
                    Overrides = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { Key, "asset:Orders-count" } })
                }
            }
        };
        if (initialize) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new GetConfigValue { Configuration = loaded, Key = Key, IntegerValue = count });
        root.Activities.Add(new Probe((c, current, provenance, _) =>
        {
            value = current;
            reader = SuperExtensions.SettingsForRun(c);
            Assert.Equal("Asset", provenance[Key]);
        }) { Count = count, Sources = source });
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true,
            projectSettings: provider);
        invoker.Invoke();
        Assert.Equal(17, value);
        Assert.Equal(value, observer.Value);
        Assert.Same(reader, observer.Reader);
        Assert.Equal(1, provider.Reads);
        Assert.Equal(1, provider.Decisions);
    }

    // Super Initialize without a policy fails the job in this mode. The workflow catches that and tries again.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARetryAfterAMissingSignedPolicyKeepsTheLoadedSettings(bool published)
    {
        using var policy = new PolicyFixture();
        policy.Machine["Super.Policy.FailMode"] = "Closed";
        policy.UseMachine();
        var observer = new Observer();
        var provider = new Provider();
        var count = new Variable<int>();
        string? limit = null;
        var root = new Sequence
        {
            Variables = { count },
            Activities =
            {
                new LoadConfiguration
                {
                    Rules = Rules,
                    Overrides = new InArgument<Dictionary<string, string>>(_ => new Dictionary<string, string>
                    {
                        { Key, "asset:Orders-count" }, { SuperExtensionsSettingKeys.MaxValueLength, "700" }
                    })
                },
                new TryCatch
                {
                    Try = new SuperInitialize(),
                    Catches =
                    {
                        new Catch<SuperAttachException>
                        {
                            Action = new ActivityAction<SuperAttachException>
                            {
                                Handler = new Probe((_, _, _, _) =>
                                {
                                    if (published) policy.Publish(new Dictionary<string, object> { [SuperExtensionsSettingKeys.MaxValueLength] = 50 });
                                })
                            }
                        }
                    }
                },
                new SuperInitialize(),
                new GetConfigValue { Key = Key, IntegerValue = count },
                new Probe((context, _, _, _) =>
                {
                    limit = ((RunConfiguration)SuperExtensions.SettingsForRun(context)!).Resolve(SuperExtensionsSettingKeys.MaxValueLength)!.GetValue();
                }) { Count = count }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: provider);
        if (!published)
        {
            Assert.Contains("There is no valid policy", Assert.Throws<SuperAttachException>(() => invoker.Invoke()).Message);
            return;
        }
        invoker.Invoke();
        Assert.Equal((17, "50", 1), (observer.Value, limit, provider.Reads));
    }

    [Fact]
    public void RejectedPolicyLeavesNoUsableConfiguration()
    {
        var root = new LoadConfiguration
        {
            Overrides = new InArgument<Dictionary<string, string>>(_ =>
                new Dictionary<string, string> { { Key, "sensitive-private-override" } })
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [], projectSettings: new Provider { Reject = true });
        var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke());
        Assert.Contains(Key, error.Message);
        Assert.DoesNotContain("sensitive-private", error.ToString());
    }

    [Fact]
    public void WorkflowServicesStillApplyWithAHostRegisteredBeforeTheLoad()
    {
        var root = new LoadConfiguration
        {
            Rules = Rules,
            Overrides = new InArgument<Dictionary<string, string>>(_ =>
                new Dictionary<string, string> { { Key, "asset:Orders-count" } })
        };
        var service = new Provider { Reject = true };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, []);
        invoker.Extensions.Add(service);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke());
        Assert.Contains(Key, error.Message);
        Assert.Equal(1, service.Reads);
        Assert.Equal(1, service.Decisions);
        Assert.DoesNotContain("Orders-count", error.ToString());
    }

    [Fact]
    public void ASecondAliasCannotDowngradeAProtectedAssetToPlainText()
    {
        var root = new Sequence
        {
            Activities =
            {
                new LoadConfiguration
                {
                    Rules = """{"Login":{"type":"Secret"}}""",
                    Overrides = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { "Region", "asset:Orders-count" }, { "Login", "asset:Orders-count" } })
                },
                new ValidateConfiguration { Schema = """{"maxProperties":0}""", ThrowOnInvalid = true },
                new GetConfigValue { Key = "Region", ValueType = "String" }
            }
        };
        var provider = new Provider();
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(provider);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke());
        Assert.Equal(1, provider.Reads);
        Assert.Contains("Region cannot change secret handling", error.Message);
    }

    [Fact]
    public void ExtraInitializerOverridesRespectTheLoadedFailJobPolicy()
    {
        var root = new Sequence
        {
            Activities =
            {
                new LoadConfiguration
                {
                    Overrides = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { SuperExtensionsSettingKeys.FailJobOnAttachFailure, "true" } })
                },
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { Key, "private-canary" } })
                }
            }
        };
        var error = Assert.Throws<SuperAttachException>(() => WorkflowInvoker.Invoke(root));
        Assert.Contains("Load Configuration", error.ToString());
        Assert.DoesNotContain("private-canary", error.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUnreadableCaptureLevelDoesNotFailTheLoad(bool asset)
    {
        CaptureLevels? levels = null;
        var sources = new Variable<Dictionary<string, string>>();
        // Either the asset or the project setting cannot be read.
        var load = WithLevel(asset ? "asset:private-canary" : null);
        load.Provenance = sources;
        var root = new Sequence
        {
            Variables = { sources },
            Activities =
            {
                load,
                new SuperInitialize(),
                new Probe((c, _, provenance, _) =>
                {
                    levels = ((RunConfiguration)SuperExtensions.SettingsForRun(c)).CaptureLevels;
                    Assert.Empty(provenance);
                }) { Sources = sources }
            }
        };
        try
        {
            MachineConfiguration.Source = () => new MemoryStream(Encoding.UTF8.GetBytes(
                $$"""{"{{SuperExtensionsSettingKeys.CaptureLevel}}":"Errors"}"""));
            new WorkflowInvoker(root).UseSuperExtensions(root, [], projectSettings: new UnreadableLevel()).Invoke();
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
        Assert.Equal(new(ActivityTelemetryLevel.Errors, ActivityTelemetryLevel.Inherit), levels);
    }

    [Theory]
    [InlineData("asset:private-canary", true)]
    [InlineData("private-canary", true)]
    [InlineData(" ", true)]
    [InlineData(null, true)]
    [InlineData("Span", false)]
    public void ARequiredOrRejectedCaptureLevelStillFailsTheLoad(string? level, bool required)
    {
        var invoker = new WorkflowInvoker(WithLevel(level));
        if (!required) invoker.Extensions.Add(new Without(SuperExtensionsSettingKeys.CaptureLevel));
        try
        {
            if (required)
                MachineConfiguration.Source = () => new MemoryStream(Encoding.UTF8.GetBytes($$"""{"{{CaptureLevels.RequiredKey}}":true}"""));
            var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke());
            Assert.Contains(SuperExtensionsSettingKeys.CaptureLevel, error.Message);
            Assert.DoesNotContain("private-canary", error.ToString());
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
    }

    [Theory]
    [InlineData("Errors", true)]
    [InlineData(" Inherit ", true)]
    [InlineData("unknown", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    public void OnlyTheMachineFileMakesTheCaptureLevelMandatory(string? level, bool required)
    {
        try
        {
            if (required)
                MachineConfiguration.Source = () => new MemoryStream(Encoding.UTF8.GetBytes($$"""{"{{CaptureLevels.RequiredKey}}":true}"""));
            var outputs = WorkflowInvoker.Invoke(WithLevel(level));
            Assert.IsType<LoadedConfiguration>(outputs["Configuration"]);
            // The run ignores a level that it does not know. A blank one is valid and means no override.
            string[] expected = level is null or "unknown" ? [] : [SuperExtensionsSettingKeys.CaptureLevel];
            Assert.Equal(expected, Assert.IsType<Dictionary<string, string>>(outputs["Provenance"]).Keys);
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
    }

    [Theory]
    [InlineData("Errors", true)]
    [InlineData("unknown", false)]
    [InlineData(null, false)]
    public void ASelfHostedRunCanLoadTheCaptureLevelThatTheMachineRequires(string? level, bool loads)
    {
        var observer = new Observer();
        CaptureLevels? levels = null;
        static Probe Fail() => new((_, _, _, _) => throw new InvalidOperationException());
        static TryCatch Caught(Activity step) => new() { Try = step, Catches = { new Catch<InvalidOperationException>() } };
        var root = new Sequence
        {
            Activities =
            {
                // The host registered its extensions. They receive nothing until the level is known.
                Caught(Fail()),
                level == null ? new LoadConfiguration() : WithLevel(level),
                new Probe((c, _, _, _) => levels = ((RunConfiguration)SuperExtensions.SettingsForRun(c)).CaptureLevels),
                Caught(Fail())
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        try
        {
            MachineConfiguration.Source = () => new MemoryStream(Encoding.UTF8.GetBytes($$"""{"{{CaptureLevels.RequiredKey}}":true}"""));
            if (loads) invoker.Invoke();
            else Assert.Contains("level", Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke()).Message);
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
        Assert.Equal(loads ? new(ActivityTelemetryLevel.Errors, ActivityTelemetryLevel.Inherit) : null, levels);
        // The first failure came before the level.
        Assert.Equal(loads ? [ActivityStates.Closed, ActivityStates.Faulted] : [], observer.States);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASelfHostedRunCanReadTheRequiredCaptureLevelFromAFolder(bool vetoed)
    {
        var replies = new OutboundTestServer.Replies((200, """{"Name":"Level","ValueType":"Text","StringValue":"Errors"}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var robot = OrchestratorRobot.Create(ExecutorFeatureKeys.AccessProvider, ExecutorFeatureKeys.AccessProviderV3);
        robot.Provider.Resource = () => Task.FromResult(server.Endpoint.AbsoluteUri);
        var observer = new Observer();
        CaptureLevels? levels = null;
        var load = WithLevel("asset:Level");
        (load.FolderId, load.RobotId, load.Scope) = (3, 5, "OR.Assets.Read");
        static TryCatch Failure() => new()
        {
            Try = new Probe((_, _, _, _) => throw new InvalidOperationException()), Catches = { new Catch<InvalidOperationException>() }
        };
        var root = new Sequence
        {
            Activities =
            {
                Failure(), load,
                new Probe((c, _, _, _) => levels = ((RunConfiguration)SuperExtensions.SettingsForRun(c)).CaptureLevels),
                Failure()
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add<IExecutorRuntime>(() => (IExecutorRuntime)(object)robot);
        if (vetoed) invoker.Extensions.Add(new Without(SuperExtensionsSettingKeys.OutboundHttp));
        try
        {
            MachineConfiguration.Source = () => new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                [CaptureLevels.RequiredKey] = true,
                [SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new { caBundle = server.Bundle, proxyMode = "none" })
            }));
            if (vetoed) Assert.Throws<InvalidOperationException>(() => invoker.Invoke());
            else invoker.Invoke();
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
        // A missing level does not lift the rules for connections.
        Assert.Equal(vetoed ? null : "OR.Assets.Read", robot.Provider.ResourceScope);
        Assert.Equal(vetoed ? 0 : 1, replies.Requests.Count);
        Assert.Equal(vetoed ? null : new(ActivityTelemetryLevel.Errors, ActivityTelemetryLevel.Inherit), levels);
        Assert.Equal(vetoed ? [] : [ActivityStates.Closed, ActivityStates.Faulted], observer.States);
    }

    [Theory]
    [InlineData("""{"Super.Extensions.CaptureLevel":{}}""", null, false, true)]
    // Something else needs the folder too.
    [InlineData("""{"Super.Extensions.CaptureLevel":{},"Orders.Url":{}}""", null, false, false)]
    [InlineData("""{"Super.Extensions.CaptureLevel":{},"Orders.Level":{}}""", null, false, false)]
    [InlineData("""{"Super.Extensions.CaptureLevel":{}}""", "Orders", false, false)]
    [InlineData("""{"Super.Extensions.CaptureLevel":{}}""", null, true, false)]
    public void AFailedConnectionCostsNothingButAnOptionalCaptureLevel(string rules, string? queue, bool required, bool loads)
    {
        var robot = OrchestratorRobot.Create(ExecutorFeatureKeys.AccessProvider, ExecutorFeatureKeys.AccessProviderV3);
        CaptureLevels? levels = null;
        var root = new Sequence
        {
            Activities =
            {
                new LoadConfiguration
                {
                    Rules = rules, FolderId = 3, RobotId = 5, Scope = "OR.Assets.Read",
                    Overrides = new InArgument<Dictionary<string, string>>(_ => new Dictionary<string, string>
                    {
                        { SuperExtensionsSettingKeys.CaptureLevel, "asset:Level" }, { "Orders.Url", "asset:Url" }, { "Orders.Level", "asset:Level" }
                    }.Where(item => rules.Contains(item.Key)).ToDictionary(item => item.Key, item => item.Value)),
                    RequiredQueues = new InArgument<string[]>(_ => queue == null ? Array.Empty<string>() : new[] { queue })
                },
                new SuperInitialize(),
                new Probe((c, _, _, _) => levels = ((RunConfiguration)SuperExtensions.SettingsForRun(c)).CaptureLevels)
            }
        };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add<IExecutorRuntime>(() => (IExecutorRuntime)(object)robot);
        try
        {
            MachineConfiguration.Source = () => new MemoryStream(Encoding.UTF8.GetBytes(
                $$"""{"{{SuperExtensionsSettingKeys.CaptureLevel}}":"Errors","{{CaptureLevels.RequiredKey}}":{{(required ? "true" : "false")}}}"""));
            if (loads) invoker.Invoke();
            else Assert.Contains("Cannot load configuration", Assert.Throws<InvalidOperationException>(() => invoker.Invoke()).Message);
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
        Assert.Equal("OR.Assets.Read", robot.Provider.ResourceScope);
        Assert.Equal(loads ? new(ActivityTelemetryLevel.Errors, ActivityTelemetryLevel.Inherit) : null, levels);
        Assert.Equal(loads ? 1 : 0, robot.Messages.Count(message => message.Contains("SUPER-D013")));
        Assert.DoesNotContain(robot.Messages, message => message.Contains(OrchestratorRobot.Private));
    }

    private static LoadConfiguration WithLevel(string? level) => new()
    {
        Rules = $$"""{ "{{SuperExtensionsSettingKeys.CaptureLevel}}": {} }""",
        Overrides = new InArgument<Dictionary<string, string>>(_ => level == null ? new Dictionary<string, string>()
            : new Dictionary<string, string> { { SuperExtensionsSettingKeys.CaptureLevel, level } })
    };

    [Fact]
    public void SerializedHandlesContainOnlyAnIdentifier()
    {
        using var secret = new NetworkCredential("", "private-canary").SecurePassword;
        var result = WorkflowInvoker.Invoke(new LoadConfiguration
        {
            AssetPrefix = "Test_",
            Credentials = new InArgument<Dictionary<string, System.Security.SecureString>>(_ =>
                new Dictionary<string, System.Security.SecureString> { { "Test_Payment", secret } })
        });
        var handle = Assert.IsType<LoadedConfiguration>(result["Configuration"]);
        var serializer = new DataContractSerializer(typeof(LoadedConfiguration));
        using var stream = new MemoryStream();
        serializer.WriteObject(stream, handle);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("private-canary", text);
        Assert.DoesNotContain("Payment", text);
        stream.Position = 0;
        Assert.Equal(handle.Id, Assert.IsType<LoadedConfiguration>(serializer.ReadObject(stream)).Id);
    }

    [Fact]
    public void ValidationCombinesSnapshotQueueAndRuleFailures()
    {
        var report = new Variable<string[]>();
        string[]? result = null;
        WorkflowInvoker.Invoke(new Sequence
        {
            Variables = { report },
            Activities =
            {
                new LoadConfiguration { AvailableQueues = new InArgument<string[]>(_ => new[] { "Orders" }) },
                new ValidateConfiguration
                {
                    Rules = Rules,
                    RequiredQueues = new InArgument<string[]>(_ => new[] { "Orders", "Private" }),
                    Errors = report
                },
                new Probe((_, _, _, errors) => result = errors) { Errors = report }
            }
        });
        Assert.NotNull(result);
        Assert.Equal(2, result.Length);
        Assert.Contains(result, e => e.Contains(Key));
        Assert.Contains(result, e => e.Contains("queue 2"));
        Assert.DoesNotContain(result, e => e.Contains("Private"));
    }

    private sealed class Probe(Action<CodeActivityContext, int, Dictionary<string, string>, string[]> capture) : CodeActivity
    {
        public InArgument<int> Count { get; set; } = new();
        public InArgument<Dictionary<string, string>> Sources { get; set; } = new();
        public InArgument<string[]> Errors { get; set; } = new();
        protected override void Execute(CodeActivityContext context) =>
            capture(context, Count.Get(context), Sources.Get(context), Errors.Get(context));
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Config probe";
        public bool AppliesTo(Activity activity) => activity is Probe;
        internal object? Reader;
        internal int Value;
        internal List<string> States { get; } = [];
        public void OnActivityClosed(ExtensionExecutionContext context) => States.Add(context.State);
        public void OnActivityStarted(ExtensionExecutionContext context)
        {
            var reader = SuperExtensions.CurrentSettings;
            Reader = reader;
            reader?.TryGetValue(Key, out Value);
        }
    }

    private sealed class UnreadableLevel : UiPath.Activities.Api.Base.IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            value = default!;
            return key == SuperExtensionsSettingKeys.CaptureLevel ? throw new IOException("private-path") : false;
        }
    }

#pragma warning disable SUPEREXP001
    private sealed class Without(string setting) : IConfigurationPolicy
    {
        public bool Allows(string key, ConfigurationValue value) => key != setting;
    }

    private sealed class Provider : UiPath.Activities.Api.Base.IActivitiesSettingsReader, IConfigurationAssetProvider, IConfigurationPolicy
    {
        internal int Reads;
        internal int Decisions;
        internal bool Reject;
        public bool TryGetValue<T>(string key, out T value)
        {
            value = default!;
            return false;
        }
        public string? GetValue(string name) => name == "Orders-count" ? (++Reads == 1 ? "17" : "23") : null;
        public bool Allows(string key, ConfigurationValue value)
        {
            if (key != Key) return true;
            Decisions++;
            return !Reject;
        }
    }
#pragma warning restore SUPEREXP001
}
