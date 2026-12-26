using System.Net;
using System.Security;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class SettingsTests
{
    private const string Collector = "http://127.0.0.1:4318";
    private const string Base = "OTEL_EXPORTER_OTLP_ENDPOINT", Traces = "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT";

    internal static OtlpSettings? Read((string Name, string Value)[] variables, List<string>? warnings = null,
        Dictionary<string, object>? project = null, Dictionary<string, string>? machine = null,
        Dictionary<string, SecureString>? credentials = null, Dictionary<string, string>? workflow = null,
        OtlpSignal signal = OtlpSignal.Traces)
    {
        var environment = variables.ToDictionary(static pair => pair.Name, static pair => pair.Value);
        var run = new RunConfiguration(project == null ? null : new ProjectSettings(project), inputs: workflow, credentials: credentials,
            environment: environment.GetValueOrDefault, machine: () => machine ?? []);
        return OtlpSettings.Read(run, signal, message => (warnings ?? []).Add(message));
    }

    private static OtlpSettings Valid(params (string Name, string Value)[] variables)
    {
        var warnings = new List<string>();
        var settings = Read([(Base, Collector), .. variables], warnings);
        Assert.Empty(warnings);
        return settings!;
    }

    [Theory]
    // The base address gets the signal's path. A path of its own stays.
    [InlineData(Base, "http://localhost:4318", "http://localhost:4318/v1/traces")]
    [InlineData(Base, "https://collector.example.org/", "https://collector.example.org/v1/traces")]
    [InlineData(Base, "https://collector.example.org/otlp", "https://collector.example.org/otlp/v1/traces")]
    [InlineData(Base, "https://collector.example.org/otlp/", "https://collector.example.org/otlp/v1/traces")]
    [InlineData(Base, "https://collector.example.org/v1/traces", "https://collector.example.org/v1/traces/v1/traces")]
    [InlineData(Base, "https://collector.example.org/otlp?tenant=a%2Fb", "https://collector.example.org/otlp/v1/traces?tenant=a%2Fb")]
    [InlineData("SUPER_OPENTELEMETRY_ENDPOINT", "https://collector.example.org", "https://collector.example.org/v1/traces")]
    // The address for traces is complete.
    [InlineData(Traces, "http://localhost:4318", "http://localhost:4318/")]
    [InlineData(Traces, "https://collector.example.org/custom/", "https://collector.example.org/custom/")]
    public void TheAddressFollowsTheSpecification(string variable, string value, string expected)
    {
        var warnings = new List<string>();
        Assert.Equal(expected, Read([(variable, value)], warnings)!.Endpoint.AbsoluteUri);
        Assert.Empty(warnings);
    }

    [Fact]
    public void VariablesOverrideProjectSettingsAndTheSpecificOneWins()
    {
        var project = new Dictionary<string, object>
        {
            [Keys.Endpoint] = "https://project.example.org",
            [Keys.Compression] = "none",
            [Keys.TimeoutMs] = 111,
            [Keys.ServiceName] = "project",
            [Keys.ResourceAttributes] = "team=project,site=a",
        };
        OtlpSettings With(params (string, string)[] variables) => Read(variables, project: project)!;
        string Service(OtlpSettings settings) => settings.Resource.For(Context()).Single(pair => pair.Key == "service.name").Value;

        var defaults = With();
        Assert.Equal("https://project.example.org/v1/traces", defaults.Endpoint.AbsoluteUri);
        Assert.Equal((false, 111d, "project"), (defaults.Compress, defaults.Timeout.TotalMilliseconds, Service(defaults)));

        (string, string)[] general =
        [
            (Base, "https://general.example.org"), ("OTEL_EXPORTER_OTLP_COMPRESSION", "gzip"),
            ("OTEL_EXPORTER_OTLP_TIMEOUT", "222"), ("OTEL_RESOURCE_ATTRIBUTES", "service.name=general,team=general"),
        ];
        var standard = With(general);
        Assert.Equal("https://general.example.org/v1/traces", standard.Endpoint.AbsoluteUri);
        Assert.Equal((true, 222d, "general"), (standard.Compress, standard.Timeout.TotalMilliseconds, Service(standard)));
        var attributes = standard.Resource.For(Context()).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Equal(("general", "a"), (attributes["team"], attributes["site"]));

        (string, string)[] traces =
        [
            .. general, (Traces, "https://traces.example.org/x"), ("OTEL_EXPORTER_OTLP_TRACES_COMPRESSION", "none"),
            ("OTEL_EXPORTER_OTLP_TRACES_TIMEOUT", "333"), ("OTEL_SERVICE_NAME", "traces"),
        ];
        var specific = With(traces);
        Assert.Equal("https://traces.example.org/x", specific.Endpoint.AbsoluteUri);
        Assert.Equal((false, 333d, "traces"), (specific.Compress, specific.Timeout.TotalMilliseconds, Service(specific)));

        // A SUPER_ variable addresses this exporter alone.
        var own = With([.. traces, ("SUPER_OPENTELEMETRY_ENDPOINT", "https://super.example.org"),
            ("SUPER_OPENTELEMETRY_COMPRESSION", "gzip"), ("SUPER_OPENTELEMETRY_TIMEOUT_MS", "444"),
            ("SUPER_OPENTELEMETRY_SERVICE_NAME", "super")]);
        Assert.Equal("https://super.example.org/v1/traces", own.Endpoint.AbsoluteUri);
        Assert.Equal((true, 444d, "super"), (own.Compress, own.Timeout.TotalMilliseconds, Service(own)));

        // Orchestrator passes a cleared value as an empty variable. The specification treats it as unset.
        var cleared = With(traces.Select(pair => (pair.Item1, " ")).ToArray());
        Assert.Equal("https://project.example.org/v1/traces", cleared.Endpoint.AbsoluteUri);
        Assert.Equal((false, 111d, "project"), (cleared.Compress, cleared.Timeout.TotalMilliseconds, Service(cleared)));
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true")]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.OpenTelemetry.Activities.OpenTelemetryExtension")]
    [InlineData("OTEL_SDK_DISABLED", "true")]
    [InlineData("OTEL_SDK_DISABLED", " TRUE ")]
    [InlineData("OTEL_TRACES_EXPORTER", "none")]
    [InlineData("OTEL_TRACES_EXPORTER", "console, zipkin")]
    [InlineData("SUPER_OPENTELEMETRY_ENABLED", "false")]
    public void EachSwitchTurnsTheSinkOffWithoutAWarning(string variable, string value)
    {
        var warnings = new List<string>();
        Assert.Null(Read([(Base, Collector), (variable, value)], warnings));
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("OTEL_SDK_DISABLED", "true")]
    [InlineData("OTEL_TRACES_EXPORTER", "none")]
    [InlineData("SUPER_OPENTELEMETRY_ENABLED", "false")]
    public void OnlyTheSwitchesOfSuperTurnOffWhatAPolicyRequires(string variable, string value)
    {
        using var policy = new PolicyFixture();
        policy.Publish(new Dictionary<string, object> { ["Super.OpenTelemetry.Enabled"] = true, ["Super.OpenTelemetry.CaptureArguments"] = false });
        (string, string)[] environment = [(Base, Collector), (variable, value), ("SUPER_OPENTELEMETRY_CAPTURE_ARGUMENTS", "true")];
        Assert.False(Read(environment, machine: policy.Machine)!.Arguments);
        Assert.Null(Read([.. environment, ("SUPER_DISABLED_EXTENSIONS", "Super.OpenTelemetry.Activities.OpenTelemetryExtension")], machine: policy.Machine));
        Assert.Null(Read([.. environment, ("SUPER_DISABLED", "true")], machine: policy.Machine));
    }

    [Theory]
    [InlineData("OTEL_SDK_DISABLED", "false")]
    [InlineData("OTEL_SDK_DISABLED", "1")]
    [InlineData("OTEL_TRACES_EXPORTER", "OTLP")]
    [InlineData("OTEL_TRACES_EXPORTER", "console,otlp")]
    public void OtherValuesLeaveTheSinkOn(string variable, string value) => Valid((variable, value));

    [Theory]
    [InlineData("")]
    [InlineData("collector:4318")]
    [InlineData("ftp://collector.example.org")]
    [InlineData("https://ada:private@collector.example.org")]
    [InlineData("https://collector.example.org/#private")]
    [InlineData("/private/path")]
    // Another host would receive the headers and the spans as plain text.
    [InlineData("http://private.example.org:4318")]
    [InlineData("http://192.0.2.1:4318")]
    public void AnUnusableAddressLeavesOneWarningWithoutTheAddress(string address)
    {
        var warnings = new List<string>();
        Assert.Null(Read([("SUPER_OPENTELEMETRY_ENDPOINT", address)], warnings));
        var warning = Assert.Single(warnings);
        Assert.StartsWith("OpenTelemetry is dormant.", warning);
        Assert.DoesNotContain("private", warning);
    }

    [Theory]
    [InlineData("http://localhost:4318")]
    [InlineData("http://127.0.0.1:4318")]
    [InlineData("http://[::1]:4318")]
    public void LoopbackCollectorsNeedNoEncryption(string address) => Assert.NotNull(Read([(Base, address)]));

    [Fact]
    public void OnlyAnOperatorCanAllowPlainHttpToAnotherHost()
    {
        const string remote = "http://collector.example.org:4318", key = "Super.OpenTelemetry.AllowPlainHttp";
        Assert.NotNull(Read([(Base, remote), ("SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP", "true")]));
        Assert.NotNull(Read([(Base, remote)], machine: new() { [key] = "true" }));

        foreach (object value in new object[] { true, "true" })
        {
            var warnings = new List<string>();
            Assert.Null(Read([(Base, remote)], warnings, project: new() { [key] = value }));
            Assert.Contains("SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP=true", Assert.Single(warnings));
        }
        Assert.Null(Read([(Base, remote), ("SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP", "yes")]));
        Assert.Null(Read([(Base, remote)], workflow: new() { [key] = "true" }));
        // The workflow cannot take the permission away either.
        Assert.NotNull(Read([(Base, remote)], machine: new() { [key] = "true" }, workflow: new() { [key] = "false" }));
    }

    [Theory]
    [InlineData("http/protobuf", true, null)]
    [InlineData("HTTP/Protobuf", true, null)]
    [InlineData("grpc", false, "gRPC is not supported")]
    [InlineData("http/json", true, "supports only http/protobuf")]
    [InlineData("private", true, "supports only http/protobuf")]
    public void OnlyHttpProtobufIsSupported(string protocol, bool active, string? expected)
    {
        foreach (var variable in new[] { "OTEL_EXPORTER_OTLP_PROTOCOL", "OTEL_EXPORTER_OTLP_TRACES_PROTOCOL" })
        {
            var warnings = new List<string>();
            Assert.Equal(active, Read([(Base, Collector), (variable, protocol)], warnings) != null);
            if (expected == null) Assert.Empty(warnings);
            else
            {
                var warning = Assert.Single(warnings);
                Assert.Contains(expected, warning);
                Assert.Contains(variable, warning);
                Assert.DoesNotContain("private", warning);
            }
        }
        // The variable for traces decides if both are set.
        Assert.NotNull(Read([(Base, Collector), ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc"), ("OTEL_EXPORTER_OTLP_TRACES_PROTOCOL", "http/protobuf")]));
    }

    [Fact]
    public void HeadersAcceptTheFormsThatBackendsDocument()
    {
        var headers = Valid(("OTEL_EXPORTER_OTLP_HEADERS",
            "api-key=abc, Authorization=Basic%20dXNlcjpwYXNz==,x-scope = a b ,,x-empty=,list=1%2C2,plus=a+b")).Headers;
        Assert.Equal(
        [
            new("api-key", "abc"), new("Authorization", "Basic dXNlcjpwYXNz=="), new("x-scope", "a b"), new("x-empty", ""),
            new("list", "1,2"), new("plus", "a+b"),
        ], headers);
        var specific = Valid(("OTEL_EXPORTER_OTLP_HEADERS", "a=1"), ("OTEL_EXPORTER_OTLP_TRACES_HEADERS", "b=2")).Headers;
        Assert.Equal([new("b", "2")], specific);
    }

    [Theory]
    [InlineData("private-value")]
    [InlineData("=private")]
    [InlineData("bad name=private")]
    [InlineData("x-key=private%0D%0AInjected: 1")]
    [InlineData("x-key=private-ä")]
    // The exporter sets these on the content.
    [InlineData("Content-Type=private")]
    [InlineData("content-length=5")]
    public void AnInvalidHeaderIsReportedByPositionOnly(string entry)
    {
        var warnings = new List<string>();
        var settings = Read([(Base, Collector), ("OTEL_EXPORTER_OTLP_HEADERS", "first=1," + entry + ",last=2")], warnings)!;
        Assert.Equal([new("first", "1"), new("last", "2")], settings.Headers);
        var warning = Assert.Single(warnings);
        Assert.Contains("header 2", warning);
        Assert.DoesNotContain("private", warning);
        Assert.DoesNotContain("x-key", warning);
    }

    [Fact]
    public void HeadersComeOnlyFromASecretSource()
    {
        // A literal in the project file would be readable by everybody with the package.
        Assert.Empty(Read([(Base, Collector)], project: new() { [Keys.Headers] = "x-key=private" })!.Headers);
        Assert.Empty(Read([(Base, Collector)], machine: new() { [Keys.Headers] = "x-key=private" })!.Headers);
        using var secret = new NetworkCredential("", "x-key=private").SecurePassword;
        var supplied = Read([(Base, Collector)], project: new() { [Keys.Headers] = "asset:Collector" }, credentials: new() { ["Collector"] = secret });
        Assert.Equal([new("x-key", "private")], supplied!.Headers);
    }

    [Theory]
    [InlineData(OtlpSignal.Traces, Keys.CaptureArguments)]
    [InlineData(OtlpSignal.Traces, Keys.CaptureExceptionMessages)]
    [InlineData(OtlpSignal.Metrics, Keys.MetricSeriesLimit)]
    [InlineData(OtlpSignal.Metrics, Keys.MetricTemporality)]
    [InlineData(OtlpSignal.Metrics, Keys.MetricQueues)]
    [InlineData(OtlpSignal.Logs, Keys.MinimumLogLevel)]
    public void AMissingAssetStopsOnlyTheSignalThatNeedsIt(object needs, string key)
    {
        var project = new Dictionary<string, object> { [key] = "asset:Missing", [Keys.Logs] = true };
        foreach (var signal in Enum.GetValues<OtlpSignal>())
        {
            if (signal.Equals(needs)) Assert.ThrowsAny<Exception>(() => Read([(Base, Collector)], project: project, signal: signal));
            else Assert.NotNull(Read([(Base, Collector)], project: project, signal: signal));
        }
        // A signal that is off reads nothing.
        project[Keys.Logs] = false;
        if (needs is OtlpSignal.Logs) Assert.Null(Read([(Base, Collector)], project: project, signal: OtlpSignal.Logs));
    }

    [Theory]
    [InlineData("OTEL_EXPORTER_OTLP_TIMEOUT", "0", 3_600_000, 0)]
    [InlineData("OTEL_EXPORTER_OTLP_TIMEOUT", "2500", 2500, 0)]
    [InlineData("OTEL_EXPORTER_OTLP_TIMEOUT", "-1", 10_000, 1)]
    [InlineData("OTEL_EXPORTER_OTLP_TIMEOUT", "private", 10_000, 1)]
    public void ATimeoutOutsideItsRangeUsesTheDefault(string variable, string value, double expected, int count)
    {
        var warnings = new List<string>();
        Assert.Equal(expected, Read([(Base, Collector), (variable, value)], warnings)!.Timeout.TotalMilliseconds);
        Assert.Equal(count, warnings.Count);
        Assert.DoesNotContain("private", string.Concat(warnings));
    }

    [Fact]
    public void DefaultsSendNoSensitiveText()
    {
        var settings = Valid();
        Assert.False(settings.Arguments);
        Assert.False(settings.Messages);
        Assert.True(settings.Compress);
        Assert.True(settings.ExceptionEvents);
        Assert.Empty(settings.Headers);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), settings.FlushTimeout);

        var warnings = new List<string>();
        settings = Read([(Base, Collector), ("SUPER_OPENTELEMETRY_CAPTURE_ARGUMENTS", "yes"), ("SUPER_OPENTELEMETRY_CAPTURE_EXCEPTION_MESSAGES", "1"),
            ("SUPER_OPENTELEMETRY_FLUSH_TIMEOUT_SECONDS", "31"), ("OTEL_EXPORTER_OTLP_COMPRESSION", "zstd")], warnings)!;
        Assert.False(settings.Arguments);
        Assert.False(settings.Messages);
        Assert.True(settings.Compress);
        Assert.Equal(TimeSpan.FromSeconds(5), settings.FlushTimeout);
        Assert.Equal(4, warnings.Count);
    }

    [Theory]
    [InlineData("OTEL_EXPORTER_OTLP_CERTIFICATE")]
    [InlineData("OTEL_EXPORTER_OTLP_TRACES_CLIENT_CERTIFICATE")]
    [InlineData("OTEL_EXPORTER_OTLP_CLIENT_KEY")]
    public void CertificateVariablesPointToOutboundHttp(string variable)
    {
        var warnings = new List<string>();
        Assert.NotNull(Read([(Base, Collector), (variable, "/private/key.pem")], warnings));
        var warning = Assert.Single(warnings);
        Assert.Contains(variable, warning);
        Assert.Contains("Outbound HTTP", warning);
        Assert.DoesNotContain("/private", warning);
    }

    internal static RunContext Context() => new(Guid.NewGuid(), new(), ValueRedaction.Default);

    [Fact]
    public void TheResourceIdentifiesTheJob()
    {
        using var job = new TestJob();
        var source = new RunMetadata { Job = JobInformation.Read(job.Executor), Labels = new("Robot 1", "Finance", "Test", "contoso") };
        var run = new RunContext(Guid.NewGuid(), source, ValueRedaction.Default);
        var resource = Valid().Resource.For(run).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Equal(new()
        {
            ["service.name"] = "Order entry",
            ["service.version"] = "1.2.3",
            ["service.instance.id"] = job.Id.ToString(),
            ["host.name"] = Environment.MachineName,
            [TelemetryConventions.JobKey] = job.Id.ToString(),
            [TelemetryConventions.RobotName] = "Robot 1",
            [TelemetryConventions.FolderName] = "Finance",
            [TelemetryConventions.TenantName] = "Test",
            [TelemetryConventions.OrganizationId] = "contoso",
        }, resource);

        // Without a job, the run's own random ID keeps two processes on one machine apart.
        run = Context();
        resource = Valid().Resource.For(run).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.StartsWith("unknown_service:", resource["service.name"]);
        Assert.Equal(run.ProvenanceId.ToString(), resource["service.instance.id"]);
        Assert.DoesNotContain(TelemetryConventions.JobKey, resource.Keys);
    }

    [Theory]
    [InlineData("deployment.environment.name=test, note = a%2Cb%3Dc ,site=K%C3%B6ln", true)]
    [InlineData("site=a,private", false)]
    [InlineData("site=a,=private", false)]
    [InlineData("site=private%2", false)]
    [InlineData("site=private%FF", false)]
    public void OneMalformedAttributeDiscardsTheWholeList(string text, bool valid)
    {
        var warnings = new List<string>();
        var settings = Read([(Base, Collector), ("OTEL_RESOURCE_ATTRIBUTES", text)], warnings)!;
        var resource = settings.Resource.For(Context()).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Equal(valid ? 6 : 3, resource.Count);
        if (valid)
        {
            Assert.Empty(warnings);
            Assert.Equal(("test", "a,b=c", "Köln"), (resource["deployment.environment.name"], resource["note"], resource["site"]));
            return;
        }
        var warning = Assert.Single(warnings);
        Assert.Contains("OTEL_RESOURCE_ATTRIBUTES", warning);
        Assert.DoesNotContain("private", warning);
    }

    [Fact]
    public void ConfiguredAttributesCannotReplaceTheJobKey()
    {
        var settings = Valid(("OTEL_RESOURCE_ATTRIBUTES", $"{TelemetryConventions.JobKey}=other,host.name=robot"));
        var resource = settings.Resource.For(Context()).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.DoesNotContain(TelemetryConventions.JobKey, resource.Keys);
        Assert.Equal("robot", resource["host.name"]);
    }

    [Fact]
    public void StudioRegistersEverySetting()
    {
        var service = new SettingsRecorder();
        OpenTelemetryDesignRegistration.Register(service);
        var category = Assert.Single(service.Categories);
        Assert.Equal((Keys.Category, "OpenTelemetry"), (category.Key, category.Header));
        var keys = typeof(Keys).GetFields().Select(field => (string)field.GetRawConstantValue()!).Where(key => key != Keys.Category);
        Assert.Equal(keys.Order(), service.Settings.Select(setting => setting.Key).Order());

        SingleValueEditorDescription<T> Setting<T>(string key) =>
            Assert.IsType<SingleValueEditorDescription<T>>(service.Settings.Single(setting => setting.Key == key));
        Assert.True(Setting<bool>(Keys.Enabled).DefaultValue);
        Assert.False(Setting<bool>(Keys.CaptureArguments).DefaultValue);
        Assert.False(Setting<bool>(Keys.CaptureExceptionMessages).DefaultValue);
        Assert.False(Setting<bool>(Keys.Logs).DefaultValue);
        var level = Assert.IsType<SingleValueSelectorDescription>(service.Settings.Single(static setting => setting.Key == Keys.MinimumLogLevel));
        Assert.Equal(("Info", "Trace,Info,Warn,Error,Fatal"), (level.DefaultValue, string.Join(",", level.Values)));
        var headers = Setting<string>(Keys.Headers);
        Assert.Empty(headers.Validate("asset:Collector headers"));
        Assert.Empty(headers.Validate(""));
        Assert.NotEmpty(headers.Validate("x-key=private"));
        var compression = Setting<string>(Keys.Compression);
        Assert.Empty(compression.Validate("None"));
        Assert.NotEmpty(compression.Validate("zstd"));
        var timeout = Setting<int>(Keys.TimeoutMs);
        Assert.Empty(timeout.Validate(0));
        Assert.NotEmpty(timeout.Validate(-1));
        var flush = Setting<int>(Keys.FlushTimeoutSeconds);
        Assert.Empty(flush.Validate(30));
        Assert.NotEmpty(flush.Validate(0));

        // The defaults shown in Studio are those of an absent setting.
        var absent = Valid();
        Assert.Equal((timeout.DefaultValue, flush.DefaultValue, compression.DefaultValue),
            ((int)absent.Timeout.TotalMilliseconds, (int)absent.FlushTimeout.TotalSeconds, absent.Compress ? "gzip" : "none"));
    }

    internal sealed class SettingsRecorder : IActivitiesSettingsService
    {
        internal List<SettingsCategory> Categories { get; } = [];
        internal List<SettingDescriptionBase> Settings { get; } = [];
        public void AddCategory(SettingsCategory category) => Categories.Add(category);
        public void AddSection(SettingsCategory category, SettingsSection section) => throw new NotSupportedException();
        public void AddSetting(SettingsEditorControlContainer parent, SettingDescriptionBase setting) => Settings.Add(setting);
        public void AddSetting(SettingsEditorControlContainer parent, SettingsEditorControl setting) => throw new NotSupportedException();
        public bool TrySetValue(string key, string value) => false;
        public Task<bool> TrySetValueAsync(string key, string value) => Task.FromResult(false);
        public IDisposable RegisterValueChangedObserver(SettingsObserver observer) => throw new NotSupportedException();
        public bool TryGetValue<T>(string key, out T value)
        {
            value = default!;
            return false;
        }
    }
}
