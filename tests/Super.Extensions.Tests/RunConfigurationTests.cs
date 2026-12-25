using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class RunConfigurationTests
{
    private const string Key = "Super.Example.QueueName";
    private const string Variable = "SUPER_EXAMPLE_QUEUE_NAME";
    private const string Secret = "synthetic-credential-please-withhold";
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)_runtime;

    [Theory]
    [InlineData("Super.AppInsights.InstrumentationKey", "SUPER_APPINSIGHTS_CONNECTION_STRING")]
    [InlineData("Super.AppInsights.ClientSecret", "SUPER_APPINSIGHTS_CLIENT_SECRET")]
    [InlineData("Super.OpenTelemetry.TimeoutMs", "SUPER_OPENTELEMETRY_TIMEOUT_MS")]
    [InlineData("Super.Extensions.FailJobOnAttachFailure", "SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE")]
    [InlineData("Super.Example.QueueName", Variable)]
    [InlineData("Custom.Example", "SUPER_CUSTOM_EXAMPLE")]
    public void LogicalNamesMapToPortableVariables(string key, string expected) =>
        Assert.Equal(expected, RunConfiguration.Variable(key));

    [Theory]
    [InlineData(true, true, true, ConfigurationSource.Environment, "from-process")]
    [InlineData(true, false, true, ConfigurationSource.Environment, "from-process")]
    [InlineData(false, true, true, ConfigurationSource.Workflow, "from-workflow")]
    [InlineData(false, false, true, ConfigurationSource.Machine, "from-machine")]
    [InlineData(false, false, false, ConfigurationSource.Project, "from-project")]
    public void OneSourcePerKeyAndNoValueInDiagnostics(bool environment, bool input, bool file,
        ConfigurationSource expected, string value)
    {
        var reader = new DictionarySettingsReader(new() { [Key] = "from-project" });
        var resolver = new RunConfiguration(reader, _runtime, input ? new() { [Key] = "from-workflow" } : null,
            environment: name => environment && name == Variable ? "from-process" : null,
            machine: () => file ? new Dictionary<string, string> { [Key] = "from-machine" } : new Dictionary<string, string>());
        Assert.False(resolver.TryGetValue(Key, out bool _));
        Assert.True(resolver.TryGetValue(Key, out string actual));
        Assert.Equal(value, actual);
        var resolved = Assert.IsType<ConfigurationValue>(resolver.Resolve(Key));
        Assert.Equal(expected, resolved.Source);
        Assert.DoesNotContain(value, resolved.ToString());
        Assert.DoesNotContain(value, JsonSerializer.Serialize(resolved));
        var entry = Assert.Single(Host.Entries);
        Assert.Contains(Key, entry.Message);
        Assert.Contains(expected.ToString(), entry.Message);
        Assert.DoesNotContain("from-", entry.Message);
    }

    [Fact]
    public void AnOptionalSettingWithAMissingAssetLeavesTheOthersUsable()
    {
        const string optional = "Super.Example.Map";
        var resolver = new RunConfiguration(new DictionarySettingsReader(new() { [Key] = "queue", [optional] = "asset:Missing" }), _runtime,
            environment: _ => null, machine: () => new Dictionary<string, string>());
        Assert.Equal("queue", resolver.ResolveOptional(Key));
        Assert.Null(resolver.ResolveOptional("Super.Example.Absent"));
        Assert.Throws<ConfigurationFailure>(() => resolver.ResolveOptional(optional));
        Assert.False(resolver.Failed);
        Assert.Equal("queue", resolver.Resolve(Key)?.GetValue());
        // Required settings keep their rule. One failure ends the configuration.
        Assert.Throws<ConfigurationFailure>(() => resolver.Resolve(optional));
        Assert.True(resolver.Failed);
    }

    [Theory]
    [InlineData("Super.Orchestrator.ClientId", "SUPER_ORCHESTRATOR_CLIENT_ID", false)]
    [InlineData("Super.Orchestrator.ClientSecret", "SUPER_ORCHESTRATOR_CLIENT_SECRET", true)]
    public void PrimaryAliasCannotBypassAnAlreadyValidatedSelection(string key, string alias, bool secret)
    {
        string current = "first";
        var state = new RunConfigurationState();
        var original = state.Current = new RunConfiguration(state: state,
            environment: name => name == alias ? current : null);
        var layers = new ConfigurationLayers();
        if (secret) layers.SecretKeys.Add(key);
        var reader = original.WithLayers(layers, state, null, null);
        Assert.Null(reader.SelectForLoad(key));
        current = "after-selection";
        var validated = reader.Resolve(key);
        Assert.Equal("first", validated!.GetValue());
        current = "after-validation";
        Assert.Same(validated, reader.Resolve(key, secret, alias));
    }

    [Fact]
    public void StandardAliasIsOptionalAndFallsBehindTheSuperVariable()
    {
        var environment = new Dictionary<string, string> { ["OTEL_SERVICE_NAME"] = "standard" };
        var first = new RunConfiguration(environment: name => environment.GetValueOrDefault(name));
        Assert.Null(first.Resolve(Key));
        Assert.Equal("standard", first.Resolve(Key, environmentVariable: "OTEL_SERVICE_NAME")!.GetValue());
        environment[Variable] = "preferred";
        Assert.Equal("standard", first.Resolve(Key, environmentVariable: "OTEL_SERVICE_NAME")!.GetValue());
        var next = new RunConfiguration(environment: name => environment.GetValueOrDefault(name));
        Assert.Equal("preferred", next.Resolve(Key, environmentVariable: "OTEL_SERVICE_NAME")!.GetValue());
        Assert.Throws<ArgumentException>(() => next.Resolve("bad\nname"));
        Assert.Throws<ArgumentException>(() => next.Resolve(Key, environmentVariable: "unsafe\nname"));
    }

    [Fact]
    public void CredentialsRequireAnExplicitSourceAndAnAssetCanNeverFallBackToAPlainInput()
    {
        var project = new DictionarySettingsReader(new()
        {
            ["Project"] = Secret, ["Reference"] = "asset:Plain", ["Super.AppInsights.ClientSecret"] = Secret,
        });
        var resolver = new RunConfiguration(project, _runtime, inputs: new() { ["Plain"] = Secret },
            machine: () => new Dictionary<string, string> { ["Machine"] = Secret });
        Assert.Null(resolver.Resolve("Project", secret: true));
        Assert.Null(resolver.Resolve("Machine", secret: true));
        Assert.Null(resolver.Resolve("Plain", secret: true));
        Assert.False(resolver.TryGetValue("Super.AppInsights.ClientSecret", out string _));
        Assert.Equal(Secret, resolver.Resolve("Reference")!.GetValue());
        Assert.Throws<ConfigurationFailure>(() => resolver.Resolve("Reference", secret: true));
        Assert.All(Host.Messages, line => Assert.DoesNotContain(Secret, line));
    }

    [Theory]
    [InlineData("Super.Orchestrator.ClientSecret")]
    [InlineData("Super.Orchestrator.PersonalAccessToken")]
    [InlineData("Super.OpenTelemetry.Headers")]
    [InlineData("Super.OpenTelemetry.ApiKey")]
    [InlineData("Super.Siem.Splunk.Token")]
    [InlineData("Super.Siem.Sentinel.ClientSecret")]
    [InlineData("Super.Siem.Sentinel.CertificatePassword")]
    [InlineData("Super.Audit.Trail.Aws.SecretAccessKey")]
    public void CredentialKeysRejectPlainDefaultsEvenForGenericLookups(string key)
    {
        var settings = new DictionarySettingsReader(new() { [key] = Secret });
        var resolver = new RunConfiguration(settings, _runtime, environment: _ => null);
        Assert.False(resolver.TryGetValue(key, out string _));
        Assert.Null(new RunConfiguration(inputs: new() { [key] = Secret }, environment: _ => null).Resolve(key));
    }

    [Fact]
    public void AnOperatorsSecretComesFromTheEnvironmentOrAnAssetThatTheOperatorNames()
    {
        const string key = "Super.Siem.Splunk.Token";
        string? Read(string? environment, string? machine = null, Dictionary<string, string>? project = null, IConfigurationPolicy? policy = null,
            Func<string, string?>? assets = null)
        {
            var run = new RunConfiguration(new DictionarySettingsReader(project?.ToDictionary(p => p.Key, p => (object)p.Value) ?? []), _runtime, project,
                provider: new Provider(assets ?? (name => name == "Token" ? Secret : null)), policy: policy,
                environment: name => name == RunConfiguration.Variable(key) ? environment : null,
                machine: () => machine == null ? new Dictionary<string, string>() : new Dictionary<string, string> { [key] = machine });
            try { return run.ResolveOperatorSecret(key); }
            // A problem with this one setting never turns the other extensions off.
            finally { Assert.False(run.Failed); }
        }

        Assert.Equal(Secret, Read(Secret));
        Assert.Equal(Secret, Read("asset:Token"));
        Assert.Equal(Secret, Read(null, "asset:Token"));
        // The machine file is plain text, and a project has no say.
        Assert.Null(Read(null, Secret));
        Assert.Null(Read(null, project: new() { [key] = "asset:Token" }));
        Assert.Throws<ConfigurationFailure>(() => Read("asset:Missing"));
        Assert.DoesNotContain(Secret, Assert.Throws<ConfigurationFailure>(() =>
            Read("asset:Token", assets: _ => throw new InvalidOperationException(Secret))).ToString());
        Assert.DoesNotContain(Secret, Assert.Throws<ConfigurationFailure>(() => Read("asset:Token", policy: new Reject())).ToString());
        Assert.All(Host.Messages, line => Assert.DoesNotContain(Secret, line));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData(" value ", "value")]
    public void ABlankStandardVariableIsAbsent(string? value, string? expected) => Assert.Equal(expected,
        new RunConfiguration(environment: name => name == "OTEL_SERVICE_NAME" ? value : null).EnvironmentValue("OTEL_SERVICE_NAME"));

    [Fact]
    public void AssetBindingPrecedesAMachineLiteralAndResolvesOnceAcrossConsumers()
    {
        var provider = new Provider(name => name == "Shared" ? Secret : null);
        var resolver = new RunConfiguration(new DictionarySettingsReader(new() { [Key] = "asset:Shared" }),
            _runtime, inputs: new() { ["Other"] = "asset:Shared" }, provider: provider,
            machine: () => new Dictionary<string, string> { [Key] = "lower" });
        System.Threading.Tasks.Parallel.For(0, 20, i =>
        {
            var result = resolver.Resolve(i % 2 == 0 ? Key : "Other", secret: i % 3 == 0)!;
            Assert.Equal(Secret, result.GetValue());
            Assert.Equal(ConfigurationSource.Asset, result.Source);
        });
        Assert.Equal(1, provider.Calls);
        Assert.Equal(2, Host.Messages.Count);
        Assert.All(Host.Messages, message =>
        {
            Assert.Contains("Asset", message);
            Assert.DoesNotContain("Shared", message);
            Assert.DoesNotContain(Secret, message);
        });
    }

    [Fact]
    public void PolicyCanVetoButNeverReplaceASelectionOrDisableAnOpsSwitch()
    {
        var policy = new Reject();
        var resolver = new RunConfiguration(new DictionarySettingsReader(new() { [Key] = "lower" }), _runtime,
            policy: policy, environment: name => name == Variable ? Secret : null);
        var error = Assert.Throws<ConfigurationFailure>(() => resolver.Resolve(Key));
        Assert.Equal(ConfigurationSource.Environment, policy.Source);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.Throws<ConfigurationFailure>(resolver.EnsureValid);
        var disabled = new RunConfiguration(policy: policy,
            machine: () => new Dictionary<string, string> { ["SUPER_DISABLED"] = "true" });
        Assert.True(disabled.Disabled);
        Assert.Equal(ConfigurationSource.Machine, disabled.DisabledBy);
        Assert.True(disabled.IsDisabled(typeof(RecordingExtension)));
    }

    [Theory]
    [InlineData(true, true, "from-process", nameof(ConfigurationSource.Environment))]
    [InlineData(false, true, "from-machine", nameof(ConfigurationSource.Machine))]
    [InlineData(false, false, null, null)]
    public void AnOperatorSettingIgnoresTheWorkflowAndTheProject(bool environment, bool file, string? expected, string? source)
    {
        var resolver = new RunConfiguration(new DictionarySettingsReader(new() { [Key] = "from-project" }), _runtime,
            new() { [Key] = "from-workflow" }, environment: name => environment && name == Variable ? "from-process" : null,
            machine: () => file ? new Dictionary<string, string> { [Key] = "from-machine" } : new Dictionary<string, string>());
        Assert.Equal(expected, resolver.ResolveOperator(Key));
        if (source == null)
        {
            Assert.Empty(Host.Entries);
            return;
        }
        var message = Assert.Single(Host.Entries).Message;
        Assert.Contains(source, message);
        Assert.DoesNotContain("from-", message);
    }

    [Fact]
    public void AnOperatorSettingIsNeverAnAssetReferenceAndThePolicyCanVetoIt()
    {
        var provider = new Provider(_ => Secret);
        var literal = new RunConfiguration(provider: provider, environment: name => name == Variable ? "asset:Folder" : null);
        Assert.Equal("asset:Folder", literal.ResolveOperator(Key));
        Assert.Equal(0, provider.Calls);
        var vetoed = new RunConfiguration(policy: new Reject(), environment: name => name == Variable ? Secret : null);
        Assert.DoesNotContain(Secret, Assert.Throws<ConfigurationFailure>(() => vetoed.ResolveOperator(Key)).ToString());
    }

    [Fact]
    public void MalformedSwitchAndUnreadableMachineConfigurationFailClosed()
    {
        foreach (var resolver in new[]
        {
            new RunConfiguration(environment: key => key == "SUPER_DISABLED" ? Secret : null),
            new RunConfiguration(machine: () => throw new UnauthorizedAccessException(Secret)),
        })
        {
            Assert.True(resolver.IsDisabled(typeof(RecordingExtension)));
            var error = Assert.Throws<ConfigurationFailure>(resolver.EnsureValid);
            Assert.DoesNotContain(Secret, error.ToString());
            Assert.Null(error.InnerException);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlobalDisableIsIdempotentAndBypassesDiscoveryAndFailJob(bool host)
    {
        using var setting = new Override("SUPER_DISABLED", "true");
        Host.Settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = true,
            [SuperExtensionsSettingKeys.ActivityRules] = "asset:Missing"
        });
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize(), new WriteMessage() } };
        var observer = new RecordingExtension();
        var invoker = new WorkflowInvoker(root);
        if (host) invoker.UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke();
        Assert.Equal(SuperAttachState.Disabled, AttachStatusStore.Last!.State);
        Assert.Null(AttachStatusStore.Last.Path);
        Assert.Empty(observer.Events);
        Assert.Contains("SUPER_DISABLED (Environment)", Assert.Single(Host.Messages));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PerExtensionSwitchFiltersOnlyTheSelectedTypeInEachInvocation(bool initialize)
    {
        var excluded = new RecordingExtension();
        var remaining = new Counter();
        var root = new Sequence();
        if (initialize) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new WriteMessage { Message = "step" });
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [excluded, remaining]);
        invoker.Extensions.Add(_runtime);
        using (new Override("SUPER_DISABLED_EXTENSIONS", typeof(RecordingExtension).FullName!))
            invoker.Invoke();
        Assert.Empty(excluded.Events);
        Assert.Equal(1, remaining.Count);
        invoker.Invoke();
        Assert.Equal(2, excluded.Events.Count);
        Assert.Equal(2, remaining.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingAssetHonorsAttachPolicyAndNeverLeaksTheReferenceOrProviderError(bool fail)
    {
        Host.Settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = "asset:private-reference",
            [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = fail
        });
        var provider = new Provider(_ => throw new InvalidOperationException(Secret));
        var invoker = new WorkflowInvoker(new SuperInitialize());
        invoker.Extensions.Add(_runtime);
        invoker.Extensions.Add(provider);
        if (fail)
        {
            var error = Assert.Throws<SuperAttachException>(() => invoker.Invoke());
            Assert.DoesNotContain(Secret, error.ToString());
        }
        else invoker.Invoke();
        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal("resolve configuration", AttachStatusStore.Last.Step);
        Assert.Equal(1, provider.Calls);
        Assert.Contains(Host.Messages, line => line.Contains("could not attach"));
        Assert.All(Host.Messages.Append(AttachStatusStore.Last.Reason!), line =>
        {
            Assert.DoesNotContain(Secret, line);
            Assert.DoesNotContain("private-reference", line);
        });
    }

    [Fact]
    public void SuppliedCredentialWinsWithoutCallingProviderAndDiagnosticScopesWithholdIt()
    {
        using var credential = new NetworkCredential("", Secret).SecurePassword;
        var provider = new Provider(_ => throw new InvalidOperationException());
        var resolver = new RunConfiguration(runtime: _runtime, credentials: new() { ["Primary"] = credential },
            inputs: new() { [Key] = "asset:Primary" }, provider: provider);
        Action<string, TraceEventType> background;
        using (new RuntimeScope(_runtime, resolver))
        {
            Assert.Equal(Secret, SuperExtensions.CurrentConfiguration!.Resolve(Key, secret: true)!.GetValue());
            Assert.Equal(Secret, resolver.Resolve("Primary", secret: true)!.GetValue());
            background = SuperExtensions.CaptureLogger();
            foreach (var level in Enum.GetValues<TraceEventType>())
                RuntimeScope.Log($"Unsafe provider text {Secret}", level);
        }
        background(Secret, TraceEventType.Error);
        Assert.Equal(0, provider.Calls);
        Assert.All(Host.Messages, message => Assert.DoesNotContain(Secret, message));
        Assert.Contains(Host.Messages, message => message.Contains("withheld"));
    }

    [Fact]
    public void RebindingKeepsResolvedCredentialsOutOfOldAndNewDiagnostics()
    {
        var state = new RunConfigurationState();
        var previous = new RunConfiguration(runtime: _runtime, state: state,
            environment: key => key == Variable ? Secret : null);
        Action<string, TraceEventType> worker;
        using (new RuntimeScope(_runtime, previous))
        {
            previous.Resolve(Key, secret: true);
            worker = SuperExtensions.CaptureLogger();
        }
        var next = new string('X', 350);
        var replacement = new RunConfiguration(runtime: _runtime, state: state,
            environment: key => key == Variable ? next : null);
        using (new RuntimeScope(_runtime, replacement))
        {
            replacement.Resolve(Key, secret: true);
            RuntimeScope.Log(Secret);
            new ExtensionFailureTracker().RecordDispatcherFailure("worker", new Exception(next));
        }
        worker(next, TraceEventType.Error);
        GC.KeepAlive(previous);
        Assert.All(Host.Messages, message =>
        {
            Assert.DoesNotContain(Secret, message);
            Assert.DoesNotContain("XXXXXXXX", message);
        });
    }

    // Every asset value stays out of diagnostics. In workflow data, an ordinary setting such as "5" is no secret.
    [Fact]
    public void OnlyCredentialsAreWithheldFromWorkflowData()
    {
        using var supplied = new NetworkCredential("", "supplied-credential").SecurePassword;
        var state = new RunConfigurationState();
        RunConfiguration Create() => new(runtime: _runtime, credentials: new() { ["Primary"] = supplied }, state: state,
            inputs: new() { ["Super.Example.Limit"] = "asset:Limit", ["Super.Example.Name"] = "asset:Primary" },
            provider: new Provider(name => name == "Limit" ? "5" : null), environment: name => name == Variable ? Secret : null,
            machine: () => new Dictionary<string, string>());
        var run = Create();
        Assert.Equal(0, run.SensitiveValueCount);
        Assert.Equal("5", run.Resolve("Super.Example.Limit")!.GetValue());
        int ordinary = run.SensitiveValueCount;
        Assert.Equal("Order 5", run.Scrub("Order 5", credentialsOnly: true));
        Assert.NotEqual("Order 5", run.Scrub("Order 5"));

        Assert.NotNull(run.Resolve(Key, secret: true));
        // A credential stays one even when an ordinary setting refers to it.
        Assert.Equal("supplied-credential", run.Resolve("Super.Example.Name")!.GetValue());
        Assert.True(run.SensitiveValueCount > ordinary);
        foreach (var binding in new[] { run, Create() })
            foreach (var text in new[] { $"Sent {Secret}.", "Sent supplied-credential." })
            {
                Assert.Equal("Configuration details withheld.", binding.Scrub(text, credentialsOnly: true));
                Assert.Equal("Configuration details withheld.", binding.Scrub(text));
            }
    }

    [Fact]
    public void ActivityLoggerUsesItsWorkflowsResolvedCredentials()
    {
        using var bind = new Override(Variable, Secret);
        var root = new Sequence { Activities = { new SuperInitialize(), new LogInActivity() } };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke();
        Assert.Contains(Host.Messages, line => line.Contains("withheld"));
        Assert.All(Host.Messages, line => Assert.DoesNotContain(Secret, line));
    }

    private sealed class LogInActivity : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            var value = SuperExtensions.ConfigurationForRun(context).Resolve(Key, secret: true)!;
            SuperExtensions.Log(context, value.GetValue());
        }
    }

    [Fact]
    public void BackgroundLoggerStopsWhenItsOriginalResolverHasBeenCollected()
    {
        var (log, previous) = CaptureAndReplace(_runtime);
        for (int attempt = 0; attempt < 5 && previous.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(previous.IsAlive);
        int before = Host.Entries.Count;
        log(Secret, TraceEventType.Error);
        Assert.Equal(before, Host.Entries.Count);
        GC.KeepAlive(_runtime);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Action<string, TraceEventType>, WeakReference) CaptureAndReplace(IExecutorRuntime runtime)
    {
        var state = new RunConfigurationState();
        var original = state.Current = new RunConfiguration(runtime: runtime, state: state,
            environment: key => key == Variable ? Secret : null);
        using var scope = new RuntimeScope(runtime, original);
        Assert.Equal(Secret, original.Resolve(Key, secret: true)?.GetValue());
        var log = SuperExtensions.CaptureLogger();
        state.Current = new RunConfiguration(runtime: runtime, state: state);
        return (log, new WeakReference(original));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingAssetDuringBufferedReplayFollowsTheAttachPolicy(bool failJob)
    {
        Host.Settings = new DictionarySettingsReader(new()
        {
            [Key] = "asset:Missing",
            [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = failJob
        });
        var extension = new ReplayLookup();
        SuperExtensions.Clear();
        try
        {
            SuperExtensions.Register(extension);
            var root = new Sequence
            {
                Activities = { new WriteMessage { Message = "before" }, new SuperInitialize(), new WriteMessage { Message = "after" } }
            };
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(_runtime);
            if (failJob) Assert.Throws<SuperAttachException>(() => invoker.Invoke());
            else invoker.Invoke();
            Assert.Equal(1, extension.Calls);
            Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
            Assert.Equal("resolve configuration", AttachStatusStore.Last.Step);
            Assert.DoesNotContain(Host.Messages, line => line.Contains("Super attached on"));
        }
        finally { SuperExtensions.Clear(); }
    }

    private sealed class ReplayLookup : IActivityExtension
    {
        public string Name => "Replay lookup";
        public int Calls { get; private set; }
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityStarted(ExtensionExecutionContext context)
        {
            Calls++;
            try { SuperExtensions.CurrentConfiguration!.Resolve(Key); }
            catch (ConfigurationFailure) { }
        }
    }

    [Fact]
    public void ReadBeforeAndAfterInitializerSharesOneProviderCallButANewRunDoesNot()
    {
        var provider = new Provider(_ => "private-result");
        Host.Settings = new DictionarySettingsReader(new() { [Key] = " asset:Queue " });
        var first = new Read();
        var last = new Read();
        var root = new Sequence
        {
            Activities =
            {
                first, new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { "Another", "asset:Queue" } })
                }, new SuperInitialize(), last
            }
        };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Extensions.Add(provider);
        for (var i = 1; i <= 2; i++)
        {
            invoker.Invoke();
            Assert.Equal(i, provider.Calls);
            Assert.Equal("private-result", first.Selected);
            Assert.Equal(first.Selected, last.Selected);
            Assert.Null(first.Another);
            Assert.Equal(last.Selected, last.Another);
        }
        Assert.All(Host.Messages, message => Assert.DoesNotContain("private-result", message));
    }

    [Fact]
    public void ConfigurationPolicyVetoTakesTheAttachFailurePath()
    {
        Host.Settings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.FailureThreshold] = 4 });
        var invoker = new WorkflowInvoker(new SuperInitialize());
        var policy = new Reject();
        invoker.Extensions.Add(_runtime);
        invoker.Extensions.Add(policy);
        invoker.Invoke();
        Assert.Equal(ConfigurationSource.Project, policy.Source);
        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Contains("policy rejected", AttachStatusStore.Last.Reason);
    }

    [Fact]
    public void GlobalDisableNeedsNeitherMachineFileNorProjectSettings()
    {
        var settings = new RunConfiguration(
            getProject: () => throw new InvalidOperationException(Secret),
            machine: () => throw new InvalidOperationException(Secret),
            environment: key => key == "SUPER_DISABLED" ? "True" : null);
        Assert.True(settings.Disabled);
        Assert.False(settings.Failed);
    }

    [Fact]
    public void EffectiveReaderPreservesStudioTypesAndSnapshotsArrays()
    {
        var defaults = new DictionarySettingsReader(new()
        {
            ["Rate"] = 0.125,
            ["Flags"] = new[] { true, false },
            ["Names"] = new[] { "one" },
            ["Counts"] = new[] { 1, 2 },
            ["Rates"] = new[] { 0.25, 0.5 }
        });
        var reader = new RunConfiguration(defaults, environment: name => name switch
        {
            "SUPER_OVERRIDE" => "[3,4]",
            "SUPER_MALFORMED" => "x",
            _ => null
        });
        Assert.True(reader.TryGetValue("Rate", out double rate));
        Assert.Equal(0.125, rate);
        Assert.True(reader.TryGetValue("Names", out string[] names));
        names[0] = "changed";
        Assert.True(reader.TryGetValue("Names", out string[] again));
        Assert.Equal("one", Assert.Single(again));
        Assert.True(reader.TryGetValue("Flags", out bool[] flags));
        Assert.Equal([true, false], flags);
        Assert.True(reader.TryGetValue("Counts", out int[] counts));
        Assert.Equal([1, 2], counts);
        Assert.True(reader.TryGetValue("Rates", out double[] rates));
        Assert.Equal([0.25, 0.5], rates);
        Assert.True(reader.TryGetValue("Override", out int[] other));
        Assert.Equal([3, 4], other);
        Assert.False(reader.TryGetValue("Malformed", out bool[] _));
    }

    [Fact]
    public void EnvironmentFailJobAppliesToStartupErrorsBeforeDiscovery()
    {
        using var malformed = new Override("SUPER_DISABLED", Secret);
        using var fail = new Override("SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE", "true");
        Host.Settings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = false });
        var invoker = new WorkflowInvoker(new SuperInitialize());
        invoker.Extensions.Add(_runtime);
        Assert.Throws<SuperAttachException>(() => invoker.Invoke());
        Assert.All(Host.Messages, line => Assert.DoesNotContain(Secret, line));
        var brokenMachine = new RunConfiguration(
            new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = true }),
            environment: _ => null, machine: () => throw new UnauthorizedAccessException());
        Assert.True(brokenMachine.FailJob());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedConfigurationPausesHostCallbacksUntilSuccessfulRetry(bool retry)
    {
        Host.Settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = "asset:Rules"
        });
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new WriteMessage { Message = "before" } }
        };
        if (retry)
        {
            root.Activities.Add(new SuperInitialize
            {
                Configuration = new InArgument<Dictionary<string, string>>(_ =>
                    new Dictionary<string, string> { { "Rules", "[]" } })
            });
            root.Activities.Add(new WriteMessage { Message = "after" });
        }
        var observer = new Counter();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke();
        Assert.Equal(retry ? 1 : 0, observer.Count);
        Assert.Equal(retry ? SuperAttachState.Attached : SuperAttachState.Failed, AttachStatusStore.Last!.State);
    }

    [Fact]
    public void StandardAliasSourceIsReportedWhenItChangesTheSelection()
    {
        var resolver = new RunConfiguration(new DictionarySettingsReader(new() { [Key] = "default" }), _runtime,
            environment: name => name == "OTEL_SERVICE_NAME" ? "override" : null);
        Assert.Equal("default", resolver.Resolve(Key)!.GetValue());
        Assert.Equal("override", resolver.Resolve(Key, environmentVariable: "OTEL_SERVICE_NAME")!.GetValue());
        Assert.Single(Host.Messages, s => s.Contains("from Project"));
        Assert.Single(Host.Messages, s => s.Contains("from Environment"));
    }

    [Fact]
    public void FirstActivityWithRobotServicesAlsoUpdatesHostCallbacks()
    {
        Host.Settings = new DictionarySettingsReader(new()
        {
            [Key] = "robot", [SuperExtensionsSettingKeys.MaxValueLength] = 77
        });
        var read = new Read();
        var root = new Sequence { Activities = { read, new WriteMessage { Message = "after" } } };
        var observer = new Counter();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke();
        Assert.Equal("robot", read.Selected);
        Assert.Same(read.Resolver, observer.Resolver);
        Assert.Equal(77, observer.Limit);
        observer.Logger!("robot callback", TraceEventType.Warning);
        Assert.Contains(Host.Messages, line => line.Contains("robot callback"));
    }

    [Fact]
    public void HostCallbacksAndActivitiesShareOnePolicyDecisionBeforeInitialization()
    {
        var host = new HostSettings();
        var read = new Read();
        var root = new Sequence { Activities = { read } };
        var observer = new HostObserver();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: host).Invoke();
        Assert.Same(observer.Resolver, read.Resolver);
        Assert.Equal(1, host.Decisions);
    }

    [Theory]
    [InlineData(SuperExtensionsSettingKeys.FailureThreshold, "3")]
    [InlineData(SuperExtensionsSettingKeys.ActivityRules, "[]")]
    [InlineData(SuperExtensionsSettingKeys.MaxValueLength, "64")]
    public void HostSuspendsBeforeFirstCallbackAndPreservesObserversForRetry(string name, string corrected)
    {
        var reader = new DictionarySettingsReader(new() { [name] = "asset:Missing" });
        var observer = new Counter();
        var root = new Sequence
        {
            Activities =
            {
                new WriteMessage { Message = "before" },
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { "Missing", corrected } })
                },
                new WriteMessage { Message = "after" }
            }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: reader).Invoke();
        Assert.Equal(1, observer.Count);
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedReadAfterBindingStopsCallbacksAndCanRebindWithoutNewRegistry(bool retry)
    {
        Host.Settings = new DictionarySettingsReader(new() { [Key] = "asset:Missing" });
        var first = new ReadFailure();
        var last = new Read();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), first, new WriteMessage { Message = "during" } }
        };
        if (retry)
        {
            root.Activities.Add(new SuperInitialize
            {
                Configuration = new InArgument<Dictionary<string, string>>(_ =>
                    new Dictionary<string, string> { { SuperExtensionsSettingKeys.FailureThreshold, "asset:Unavailable" } })
            });
            root.Activities.Add(new SuperInitialize
            {
                Configuration = new InArgument<Dictionary<string, string>>(_ =>
                    new Dictionary<string, string> { { "Missing", "fixed" }, { SuperExtensionsSettingKeys.MaxValueLength, "51" } })
            });
            root.Activities.Add(last);
            root.Activities.Add(new WriteMessage { Message = "after" });
        }
        var observer = new Counter();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke();
        Assert.True(first.Failed);
        Assert.Equal(retry ? 1 : 0, observer.Count);
        if (!retry) return;
        Assert.Equal("fixed", last.Selected);
        Assert.Same(last.Resolver, observer.Resolver);
        Assert.Equal(51, observer.Limit);
        Assert.Same(first.Registry, last.Registry);
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
    }

    // The dispatcher discards records until the settings work again, so it can miss a start.
    [Fact]
    public void AnActivityThatStartedWhileTheSettingsFailedCanHaveRun()
    {
        Host.Settings = new DictionarySettingsReader(new() { [Key] = "asset:Missing" });
        var failure = new ReadFailure();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize(),
                new System.Activities.Statements.Parallel
                {
                    CompletionCondition = true,
                    Branches =
                    {
                        new Sequence { Activities = { failure, new Delay { Duration = TimeSpan.FromMinutes(5) } } },
                        new SuperInitialize
                        {
                            Configuration = new InArgument<Dictionary<string, string>>(_ => new Dictionary<string, string> { { "Missing", "fixed" } })
                        }
                    }
                }
            }
        };
        var observer = new DelayObserver();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(15));
        Assert.True(failure.Failed);
        var delay = Assert.Single(observer.Ended);
        Assert.Equal("Canceled", delay.State);
        Assert.Null(delay.Duration);
        Assert.False(delay.NeverRan);
    }

    private sealed class DelayObserver : IActivityExtension
    {
        public string Name => nameof(DelayObserver);
        public List<ExtensionExecutionContext> Ended { get; } = [];
        public bool AppliesTo(Activity activity) => activity is Delay;
        public void OnActivityClosed(ExtensionExecutionContext context) => Ended.Add(context);
    }

    private sealed class ReadFailure : CodeActivity
    {
        public bool Failed { get; private set; }
        public object? Registry { get; private set; }
        protected override void Execute(CodeActivityContext context)
        {
            Registry = SuperExtensions.ForRun(context);
            try { SuperExtensions.ConfigurationForRun(context).Resolve(Key); }
            catch (ConfigurationFailure) { Failed = true; }
        }
    }

    [Fact]
    public void CustomHostCanSupplyServicesBeforeInitializationWithoutAProject()
    {
        var host = new HostSettings();
        var read = new Read();
        var root = new Sequence { Activities = { read } };
        var observer = new HostObserver();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: host).Invoke();
        Assert.Equal("private-result", read.Selected);
        Assert.Equal(read.Selected, observer.Selected);
        Assert.Equal(1, host.Calls);
    }

    private sealed class HostSettings : UiPath.Activities.Api.Base.IActivitiesSettingsReader, IConfigurationAssetProvider, IConfigurationPolicy
    {
        public int Calls { get; private set; }
        public int Decisions { get; private set; }
        public bool Allows(string key, ConfigurationValue value)
        {
            if (key == Key) Decisions++;
            return true;
        }
        public string? GetValue(string name) { Calls++; return "private-result"; }
        public bool TryGetValue<T>(string key, out T value)
        {
            if (key == Key && "asset:Queue" is T reference)
            {
                value = reference;
                return true;
            }
            value = default!;
            return false;
        }
    }

    private sealed class HostObserver : IActivityExtension
    {
        public string Name => "Host observer";
        public string? Selected { get; private set; }
        public bool AppliesTo(Activity activity) => activity is Sequence;
        public IConfigurationResolver? Resolver { get; private set; }
        public void OnActivityStarted(ExtensionExecutionContext context)
        {
            Resolver = SuperExtensions.CurrentConfiguration;
            Selected = Resolver?.Resolve(Key)?.GetValue();
        }
    }

    private sealed class Read : CodeActivity
    {
        public object? Registry { get; private set; }
        public IConfigurationResolver? Resolver { get; private set; }
        public string? Selected { get; private set; }
        public string? Another { get; private set; }
        protected override void Execute(CodeActivityContext context)
        {
            var settings = SuperExtensions.ConfigurationForRun(context);
            Registry = SuperExtensions.ForRun(context);
            Resolver = settings;
            Selected = settings.Resolve(Key)?.GetValue();
            Another = settings.Resolve("Another")?.GetValue();
        }
    }

    private sealed class Override : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;
        public Override(string name, string value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }
        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }

    private sealed class Provider(Func<string, string?> get) : IConfigurationAssetProvider
    {
        public int Calls { get; private set; }
        public string? GetValue(string name) { Calls++; return get(name); }
    }

    private sealed class Reject : IConfigurationPolicy
    {
        public ConfigurationSource? Source { get; private set; }
        public bool Allows(string key, ConfigurationValue value)
        {
            Source = value.Source;
            return false;
        }
    }

    private sealed class Counter : IActivityExtension
    {
        public string Name => "Count";
        public int Count { get; private set; }
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public IConfigurationResolver? Resolver { get; private set; }
        public int Limit { get; private set; }
        public Action<string, TraceEventType>? Logger { get; private set; }
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Logger = SuperExtensions.CaptureLogger();
            Resolver = SuperExtensions.CurrentConfiguration;
            Limit = context.Redaction.MaxLength;
            Count++;
        }
    }
}
#pragma warning restore SUPEREXP001
