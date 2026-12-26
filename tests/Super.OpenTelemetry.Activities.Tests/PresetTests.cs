using System.Globalization;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;
using static Super.OpenTelemetry.Activities.OtlpSignal;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class PresetTests
{
    private const string Preset = "SUPER_OPENTELEMETRY_PRESET", Key = "SUPER_OPENTELEMETRY_API_KEY";
    private const string Own = "SUPER_OPENTELEMETRY_ENDPOINT", Base = "OTEL_EXPORTER_OTLP_ENDPOINT";
    private const string Token = "synthetic-token", Pair = "123456:" + Token, Site = "https://backend.example.org";

    private static OtlpTarget? Target(OtlpSignal signal, (string Name, string Value)[] variables, List<string>? warnings = null,
        Dictionary<string, object>? project = null, Dictionary<string, SecureString>? credentials = null)
    {
        var environment = variables.ToDictionary(static pair => pair.Name, static pair => pair.Value);
        var run = new RunConfiguration(project == null ? null : new ProjectSettings(project), credentials: credentials,
            environment: environment.GetValueOrDefault, machine: () => new Dictionary<string, string>());
        return OtlpTarget.Read(run, signal, message => (warnings ?? []).Add(message));
    }

    private static string Encoded(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    /// <summary>What each vendor documents, written down a second time. Null means that a signal is not accepted.</summary>
    public static readonly TheoryData<string, string?, string?, string?, string?, string?, string?> Documented = new()
    {
        { "Generic OTLP", "/v1/traces", "/v1/metrics", "/v1/logs", null, null, null },
        { "OpenTelemetry Collector", "/v1/traces", "/v1/metrics", "/v1/logs", null, null, null },
        { "Azure Monitor", "/v1/traces", "/v1/metrics", "/v1/logs", null, null, "delta" },
        { "Datadog", "/v1/traces", "/v1/metrics", "/v1/logs", "dd-api-key", Token, "delta" },
        { "Grafana Cloud", "/v1/traces", "/v1/metrics", "/v1/logs", "Authorization", "Basic " + Encoded(Pair), "cumulative" },
        { "Honeycomb", "/v1/traces", "/v1/metrics", "/v1/logs", "x-honeycomb-team", Token, null },
        { "New Relic", "/v1/traces", "/v1/metrics", "/v1/logs", "api-key", Token, "delta" },
        { "Dynatrace", "/v1/traces", "/v1/metrics", "/v1/logs", "Authorization", "Bearer " + Token, "delta" },
        { "Elastic", "/v1/traces", "/v1/metrics", "/v1/logs", "Authorization", "ApiKey " + Token, "delta" },
        { "Splunk Observability", "/v2/trace/otlp", "/v2/datapoint/otlp", null, "X-SF-Token", Token, "delta" },
        { "Sentry", "/v1/traces", null, "/v1/logs", "x-sentry-auth", "sentry sentry_key=" + Token, null },
        { "Prometheus", null, "/v1/metrics", null, null, null, "cumulative" },
    };

    [Theory]
    [MemberData(nameof(Documented))]
    public void EachSignalGoesWhereTheVendorDocuments(string preset, string? traces, string? metrics, string? logs,
        string? header, string? value, string? temporality)
    {
        foreach (var (signal, path) in new[] { (Traces, traces), (Metrics, metrics), (Logs, logs) })
        {
            var warnings = new List<string>();
            (string, string)[] variables = [(Preset, preset), (Own, Site + "/base")];
            if (header != null) variables = [.. variables, (Key, preset == "Grafana Cloud" ? Pair : Token)];
            var target = Target(signal, variables, warnings);
            if (path == null)
            {
                // The metric exporter of #14 and the log exporter of #138 stop here.
                Assert.Null(target);
                Assert.StartsWith($"OpenTelemetry sends no {signal.ToString().ToLowerInvariant()}. {preset} accepts only", Assert.Single(warnings));
                // A variable changes the address and not what the backend accepts.
                var specific = $"OTEL_EXPORTER_OTLP_{signal.ToString().ToUpperInvariant()}_ENDPOINT";
                Assert.Null(Target(signal, [.. variables, (specific, Site), (Base, Site)]));
                continue;
            }
            Assert.Empty(warnings);
            Assert.Equal(Site + "/base" + path, target!.Address.AbsoluteUri);
            KeyValuePair<string, string>[] expected = header == null ? [] : [new(header, value!)];
            if ((preset, signal) == ("Datadog", Traces)) expected = [.. expected, new("compute_stats", "true")];
            Assert.Equal(expected, target.Headers);
            if (signal == Metrics) Assert.Equal(temporality, target.Temporality);
            else Assert.Null(target.Temporality);
        }
    }

    [Theory]
    [MemberData(nameof(Documented))]
    public void AJobSendsTheKeyInItsHeaderAndNowhereElse(string preset, string? traces, string? metrics, string? logs,
        string? header, string? value, string? temporality)
    {
        _ = (metrics, logs, temporality);
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address + "/base");
        job.Settings[Keys.Preset] = preset;
        job.Settings[Keys.CaptureArguments] = true;
        var secret = preset == "Grafana Cloud" ? Pair : Token;
        var steps = new[] { secret, Token, Encoded(Pair), value ?? "" }.Select((text, i) => Work("Step " + i, "Sent " + text));
        using (new Variables((Key, header == null ? null : secret), ("SUPER_DIAGNOSTICS", "Verbose")))
            job.Run(Workflow(steps.ToArray()));

        Assert.DoesNotContain(job.Robot.Messages, message => header != null && (message.Contains(Token) || message.Contains(Encoded(Pair))));
        Assert.DoesNotContain(job.Settings.Values, setting => setting is string text && text.Contains(Token));
        if (traces == null)
        {
            Assert.Empty(receiver.Requests);
            var warning = Assert.Single(job.Warnings, message => message.Contains("SUPER-D021"));
            Assert.Contains("OpenTelemetry sends no traces. Prometheus accepts only metrics over OTLP.", warning);
            return;
        }
        Assert.DoesNotContain(job.Warnings, message => message.Contains("SUPER-D021"));
        Assert.NotEmpty(receiver.Requests);
        Assert.All(receiver.Requests, request =>
        {
            Assert.Equal(("POST", "/base" + traces), (request.Method, request.Path));
            Assert.Equal("application/x-protobuf", request.Headers["Content-Type"]);
            if (header != null) Assert.Equal(value, request.Headers[header]);
            Assert.Equal(preset == "Datadog" ? "true" : null, request.Headers.GetValueOrDefault("compute_stats"));
            // The text of the first steps repeats the key. Super withholds what it knows to be a credential.
            var body = Encoding.UTF8.GetString(request.Body);
            Assert.Equal(header == null, body.Contains(Token));
            if (preset == "Grafana Cloud") Assert.DoesNotContain(Encoded(Pair), body);
        });
        Assert.Contains(receiver.Spans, span => span.Name == "Step 0");
    }

    [Theory]
    // A line end is easy to paste with the key. The header is sent without it, so that form must be withheld too.
    [InlineData("Datadog", Token + "\n", Token)]
    [InlineData("New Relic", " " + Token, Token)]
    [InlineData("Dynatrace", Token + "\n", "Bearer " + Token)]
    [InlineData("Elastic", Token + " ", "ApiKey " + Token)]
    [InlineData("Sentry", Token + "\r\n", "sentry sentry_key=" + Token)]
    [InlineData("Grafana Cloud", Pair + "\n", "Basic MTIzNDU2OnN5bnRoZXRpYy10b2tlbg==")]
    // The encoded form of the pair and a line end, as echo and base64 produce it.
    [InlineData("Grafana Cloud", "MTIzNDU2OnN5bnRoZXRpYy10b2tlbgo=\n", "Basic MTIzNDU2OnN5bnRoZXRpYy10b2tlbg==")]
    public void SpaceAroundTheKeyIsNeitherSentNorHidesItFromTheProtection(string preset, string key, string value)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.Preset] = preset;
        job.Settings[Keys.CaptureArguments] = true;
        using (new Variables((Key, key), ("SUPER_DIAGNOSTICS", "Verbose")))
            job.Run(Workflow(Work("Step", "Sent " + Token)));

        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains(Token));
        Assert.Contains(receiver.Spans, span => span.Name == "Step");
        Assert.All(receiver.Requests, request =>
        {
            Assert.Contains(value, request.Headers.Values);
            Assert.DoesNotContain(Token, Encoding.UTF8.GetString(request.Body));
        });
    }

    // Encoded spaces in front of the value mean nothing.
    [Theory, InlineData("Grafana Cloud", "Basic "), InlineData("Generic OTLP", "basic "), InlineData("Grafana Cloud", " \t Basic ")]
    public void AnExplicitBasicHeaderAlsoProtectsWhatItEncodes(string preset, string scheme)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.Preset] = preset;
        job.Settings[Keys.CaptureArguments] = true;
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=" + Uri.EscapeDataString(scheme + Encoded(Pair))), ("SUPER_DIAGNOSTICS", "Verbose")))
            job.Run(Workflow(Work("Step", "Sent " + Token)));

        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains(Token));
        Assert.Contains(receiver.Spans, span => span.Name == "Step");
        Assert.All(receiver.Requests, request =>
        {
            Assert.Equal(scheme.TrimStart() + Encoded(Pair), request.Headers["Authorization"]);
            Assert.DoesNotContain(Token, Encoding.UTF8.GetString(request.Body));
        });
    }

    // The list spells a value for a header. A workflow can spell the same value for an address.
    [Fact]
    public void AValueOfTheHeaderListIsFoundInAnotherSpelling()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.CaptureArguments] = true;
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=Bearer%20My%26key%21long")))
            job.Run(Workflow(Work("Step", "https://host/?q=My%26key%21long&n=1")));

        Assert.All(receiver.Requests, request => Assert.Equal("Bearer My&key!long", request.Headers["Authorization"]));
        Assert.Equal("https://host/?q=[redacted:secret]&n=1",
            Assert.Single(receiver.Spans, span => span.Name == "Step").Attributes[TelemetryConventions.ArgumentPrefix + "Message"]);
    }

    [Theory]
    [InlineData("Sentry", "x-sentry-auth=sentry%20sentry_key=" + Token, "sentry sentry_key=" + Token)]
    [InlineData("Sentry", "X-Sentry-Auth=Sentry%20sentry_version%3D7%2C%20sentry_key%3D" + Token + "%2C%20sentry_client%3Drpa",
        "Sentry sentry_version=7, sentry_key=" + Token + ", sentry_client=rpa")]
    [InlineData("Generic OTLP", "x-sentry-auth=Sentry sentry_secret=" + Token, "Sentry sentry_secret=" + Token)]
    public void AnExplicitSentryHeaderAlsoProtectsItsKey(string preset, string header, string value)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.Preset] = preset;
        job.Settings[Keys.CaptureArguments] = true;
        // The key of the preset is not needed, so its missing asset does not matter.
        job.Settings[Keys.ApiKey] = "asset:Missing";
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", header), ("SUPER_DIAGNOSTICS", "Verbose")))
            job.Run(Workflow(Work("Step", "Sent " + Token)));

        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains(Token));
        Assert.Contains(receiver.Spans, span => span.Name == "Step");
        Assert.All(receiver.Requests, request =>
        {
            Assert.Equal(value, request.Headers["x-sentry-auth"]);
            Assert.DoesNotContain(Token, Encoding.UTF8.GetString(request.Body));
        });
    }

    [Fact]
    public void ForEachSettingTheHigherSourceWins()
    {
        const string traces = "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT";
        // From the lowest source to the highest. Each step adds one and keeps those below it.
        var project = new Dictionary<string, object> { [Keys.Preset] = "OpenTelemetry Collector" };
        string Address(params (string, string)[] variables) => Target(Traces, variables, project: project)!.Address.AbsoluteUri;
        Assert.Equal("http://localhost:4318/v1/traces", Address());
        project[Keys.Endpoint] = "https://project.example.org";
        Assert.Equal("https://project.example.org/v1/traces", Address());
        Assert.Equal("https://general.example.org/v1/traces", Address((Base, "https://general.example.org")));
        Assert.Equal("https://traces.example.org/", Address((Base, "https://general.example.org"), (traces, "https://traces.example.org")));
        Assert.Equal("https://super.example.org/v1/traces",
            Address((Base, "https://general.example.org"), (traces, "https://traces.example.org"), (Own, "https://super.example.org")));
        // A cleared variable counts as unset for the standard ones and for the preset below Super's own.
        Assert.Equal("https://project.example.org/v1/traces", Address((Base, ""), (traces, " ")));
        Assert.Equal("http://localhost:4318/v1/traces", Address((Own, "")));
        Assert.Equal("http://localhost:4318/v1/traces", Address((Own, ""), (traces, "https://traces.example.org")));

        // The variable selects another preset than the project.
        Assert.Equal("https://project.example.org/v2/trace/otlp", Address((Preset, "splunkobservability"), (Key, Token)));
    }

    [Fact]
    public void ForEachHeaderTheHigherSourceWins()
    {
        using var headers = new NetworkCredential("", "DD-API-KEY=project,x-team=rpa").SecurePassword;
        using var key = new NetworkCredential("", "project-key").SecurePassword;
        var project = new Dictionary<string, object>
        {
            [Keys.Preset] = "Datadog", [Keys.Endpoint] = Site, [Keys.ApiKey] = "asset:Key",
        };
        var credentials = new Dictionary<string, SecureString> { ["Key"] = key, ["Headers"] = headers };
        KeyValuePair<string, string>[] Headers(params (string, string)[] variables) =>
            Target(Traces, variables, project: project, credentials: credentials)!.Headers.ToArray();

        // The key of the preset, first from the asset and then from the variable.
        Assert.Equal([new("dd-api-key", "project-key"), new("compute_stats", "true")], Headers());
        Assert.Equal([new("dd-api-key", "variable-key"), new("compute_stats", "true")], Headers((Key, "variable-key")));
        // Explicit headers replace those of the same name and keep the others.
        Assert.Equal([new("compute_stats", "false"), new("dd-api-key", "project-key")],
            Headers(("OTEL_EXPORTER_OTLP_HEADERS", "compute_stats=false")));
        project[Keys.Headers] = "asset:Headers";
        Assert.Equal([new("DD-API-KEY", "project"), new("x-team", "rpa"), new("compute_stats", "true")], Headers((Key, "variable-key")));
        Assert.Equal([new("dd-api-key", "general"), new("compute_stats", "true")], Headers(("OTEL_EXPORTER_OTLP_HEADERS", "dd-api-key=general")));
        Assert.Equal([new("dd-api-key", "own"), new("compute_stats", "true")],
            Headers(("OTEL_EXPORTER_OTLP_HEADERS", "dd-api-key=general"), ("SUPER_OPENTELEMETRY_HEADERS", "dd-api-key=own")));

        // The key is not needed then, so its missing asset does not stop the job.
        project[Keys.ApiKey] = "asset:Missing";
        Assert.Equal("project", Headers()[0].Value);
    }

    [Theory]
    // Vendors show the base address or the complete address of one signal.
    [InlineData("Sentry", "https://o1.example.org/api/2/integration/otlp/", "https://o1.example.org/api/2/integration/otlp/v1/traces")]
    [InlineData("Sentry", "https://o1.example.org/api/2/integration/otlp/v1/traces", "https://o1.example.org/api/2/integration/otlp/v1/traces")]
    [InlineData("Sentry", "https://o1.example.org/api/2/integration/otlp/v1/logs/", "https://o1.example.org/api/2/integration/otlp/v1/traces")]
    [InlineData("Splunk Observability", "https://ingest.example.org/v2/datapoint/otlp", "https://ingest.example.org/v2/trace/otlp")]
    [InlineData("Datadog", "https://otlp.example.org/v1/traces?a=b", "https://otlp.example.org/v1/traces?a=b")]
    public void ACompleteAddressOfOneSignalWorksToo(string preset, string address, string expected) =>
        Assert.Equal(expected, Target(Traces, [(Preset, preset), (Own, address), (Key, Token)])!.Address.AbsoluteUri);

    [Fact]
    public void AStandardVariableKeepsTheStandardPath()
    {
        (string, string)[] splunk = [(Preset, "Splunk Observability"), (Key, Token)];
        Assert.Equal(Site + "/v1/traces", Target(Traces, [.. splunk, (Base, Site)])!.Address.AbsoluteUri);
        Assert.Equal(Site + "/x", Target(Traces, [.. splunk, ("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", Site + "/x")])!.Address.AbsoluteUri);
        Assert.Equal(Site + "/v1/traces/v1/traces", Target(Traces, [(Own, Site + "/v1/traces")])!.Address.AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://dce.eastus-1.ingest.monitor.azure.com/datacollectionRules/dcr-1/streams/Microsoft-OTLP-Traces/otlp/v1/traces")]
    [InlineData("https://dce.eastus-1.metrics.ingest.monitor.azure.com")]
    public void AzureMonitorNeedsACollector(string? address)
    {
        foreach (var variable in new[] { Own, Base, "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT" })
        {
            var warnings = new List<string>();
            (string, string)[] variables = [(Preset, "AzureMonitor"), ("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=Bearer " + Token)];
            if (address != null) variables = [.. variables, (variable, address)];
            Assert.Null(Target(Traces, variables, warnings));
            var warning = Assert.Single(warnings);
            Assert.StartsWith("OpenTelemetry is dormant. The preset Azure Monitor", warning);
            Assert.Contains("your own OpenTelemetry Collector", warning);
            Assert.Contains("M.Super.AppInsights.Activities", warning);
            Assert.DoesNotContain("dcr-1", warning);
        }
    }

    [Theory]
    [InlineData("Datadog", null, null, "has no address")]
    [InlineData("Datadog", Site, null, "needs a key")]
    [InlineData("Datadog", Site, " ", "needs a key")]
    [InlineData("Datadog", Site, "private\r\nx-injected: 1", "characters that a header cannot hold")]
    [InlineData("Datadog", Site, "private-ä", "characters that a header cannot hold")]
    [InlineData("Grafana Cloud", Site, "glc_private", "the instance ID, a colon and the token")]
    [InlineData("Grafana Cloud", Site, "cHJpdmF0ZQ==", "the instance ID, a colon and the token")]
    [InlineData("Grafana Cloud", Site, "private:", "the instance ID, a colon and the token")]
    [InlineData("Grafana Cloud", Site, ":private", "the instance ID, a colon and the token")]
    [InlineData("Grafana Cloud", Site, "cHJpdmF0ZTo=", "the instance ID, a colon and the token")]
    [InlineData("private", Site, "private", "The preset must be one of Generic OTLP, OpenTelemetry Collector, Azure Monitor,")]
    public void AnUnusableSettingIsReportedByItsKindOnly(string preset, string? address, string? key, string expected)
    {
        var warnings = new List<string>();
        (string, string)[] variables = [(Preset, preset)];
        if (address != null) variables = [.. variables, (Own, address)];
        if (key != null) variables = [.. variables, (Key, key)];
        Assert.Null(Target(Traces, variables, warnings));
        var warning = Assert.Single(warnings);
        Assert.StartsWith("OpenTelemetry is dormant.", warning);
        Assert.Contains(expected, warning);
        Assert.DoesNotContain("private", warning);
        Assert.DoesNotContain("cHJp", warning);
    }

    [Fact]
    public void AKeyWithoutAHeaderIsNotSent()
    {
        var warnings = new List<string>();
        Assert.Empty(Target(Traces, [(Own, Site), (Key, Token)], warnings)!.Headers);
        var warning = Assert.Single(warnings);
        Assert.Contains("ignored the API key", warning);
        Assert.DoesNotContain(Token, warning);
    }

    [Theory]
    [InlineData("Generic OTLP")]
    [InlineData("OpenTelemetry Collector")]
    [InlineData("Azure Monitor")]
    public void AMissingAssetOfAnUnusedKeyDoesNotStopTheRun(string preset)
    {
        // The project sends to a vendor. A variable moves this Robot to a Collector, which holds the key.
        var project = new Dictionary<string, object> { [Keys.Preset] = "Datadog", [Keys.Endpoint] = Site, [Keys.ApiKey] = "asset:Missing" };
        var environment = new Dictionary<string, string> { [Preset] = preset, [Own] = "http://localhost:4318" };
        var run = new RunConfiguration(new ProjectSettings(project), environment: environment.GetValueOrDefault,
            machine: () => new Dictionary<string, string>());
        var warnings = new List<string>();
        var target = OtlpTarget.Read(run, Traces, warnings.Add);
        Assert.Equal("http://localhost:4318/v1/traces", target!.Address.AbsoluteUri);
        Assert.Empty(target.Headers);
        Assert.Empty(warnings);
        // A failed run stops every sink and not only this one.
        Assert.False(run.Failed);
    }

    [Fact]
    public void TheKeyComesOnlyFromASecretSource()
    {
        var project = new Dictionary<string, object> { [Keys.Preset] = "New Relic", [Keys.Endpoint] = Site, [Keys.ApiKey] = Token };
        Assert.Null(Target(Traces, [], project: project));
        // The backend shows the encoded pair too.
        Assert.Equal("Basic " + Encoded(Pair),
            Target(Traces, [(Preset, "GRAFANA cloud"), (Own, Site), (Key, Encoded(Pair))])!.Headers.Single().Value);
    }

    [Fact]
    public void StudioOffersEveryPreset()
    {
        var service = new SettingsTests.SettingsRecorder();
        OpenTelemetryDesignRegistration.Register(service);
        var preset = Assert.IsType<SingleValueSelectorDescription>(service.Settings.Single(setting => setting.Key == Keys.Preset));
        Assert.Equal(Documented.Select(row => (string)((object?[])row)[0]!), preset.Values);
        Assert.Equal("Generic OTLP", preset.DefaultValue);
        var key = Assert.IsType<SingleValueEditorDescription<string>>(service.Settings.Single(setting => setting.Key == Keys.ApiKey));
        Assert.Empty(key.Validate("asset:Backend"));
        Assert.NotEmpty(key.Validate(Token));
    }

    [Fact]
    public void RequestsFitTheSmallestDocumentedLimit()
    {
        var limits = OtlpPreset.All.SelectMany(preset => Enum.GetValues<OtlpSignal>().Select(signal => preset.For(signal)?.MaxBytes)).OfType<long>();
        Assert.InRange(OtlpRequest.MaxBytes, 1, limits.Min());
    }

    private static JsonElement File()
    {
        using var stream = typeof(OtlpPreset).Assembly.GetManifestResourceStream("Super.OpenTelemetry.Activities.Resources.Presets.json")!;
        return JsonDocument.Parse(stream).RootElement;
    }

    [Fact]
    public void TheFileHasNoUnknownOrUnsafeValue()
    {
        static void Known(JsonElement element, params string[] names) =>
            Assert.Empty(element.EnumerateObject().Select(property => property.Name).Except(names));
        var root = File();
        Known(root, "reviewed", "presets");
        Assert.True(DateOnly.TryParseExact(root.GetProperty("reviewed").GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
        foreach (var preset in root.GetProperty("presets").EnumerateArray())
        {
            Known(preset, "name", "example", "endpoint", "key", "traces", "metrics", "logs", "refusedHost", "hint", "sources", "unverified");
            if (preset.TryGetProperty("key", out var key))
            {
                Known(key, "header", "format", "pair");
                Assert.Contains("{key}", key.GetProperty("format").GetString());
            }
            Assert.All(preset.GetProperty("sources").EnumerateArray(), source => Assert.StartsWith("https://", source.GetString()));
            Assert.NotEmpty(preset.GetProperty("sources").EnumerateArray());
            foreach (var name in new[] { "traces", "metrics", "logs" })
            {
                if (!preset.TryGetProperty(name, out var signal)) continue;
                Known(signal, "path", "temporality", "maxBytes", "headers");
                if (signal.TryGetProperty("temporality", out var temporality))
                {
                    Assert.Equal("metrics", name);
                    Assert.Contains(temporality.GetString(), new[] { "delta", "cumulative" });
                }
            }
        }
    }

    [Fact]
    public void TheGuideRepeatsTheFile()
    {
        var guide = System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "opentelemetry-backends.md")).ReplaceLineEndings("\n");
        var root = File();
        Assert.Contains($"documentation of each vendor on {root.GetProperty("reviewed").GetString()}.", guide);
        var presets = root.GetProperty("presets").EnumerateArray().ToArray();
        var sections = guide.Split("\n### ")[1..];
        Assert.Equal(presets.Select(preset => preset.GetProperty("name").GetString()), sections.Select(section => section.Split('\n')[0]));
        foreach (var (preset, text) in presets.Zip(sections))
        {
            var section = text.Split("\n## ")[0];
            string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.ToString() : null;
            string Signal(string name)
            {
                if (!preset.TryGetProperty(name, out var signal)) return "Not accepted";
                var row = $"`{Text(signal, "path") ?? "v1/" + name}`";
                if (signal.TryGetProperty("headers", out var headers))
                    row += " with " + string.Join(" and ", headers.EnumerateObject().Select(header => $"`{header.Name}: {header.Value}`"));
                if (Text(signal, "temporality") is { } temporality) row += $", {temporality} temporality";
                if (Text(signal, "maxBytes") is { } bytes) row += string.Create(CultureInfo.InvariantCulture, $", up to {long.Parse(bytes):N0} bytes");
                return row;
            }
            var key = preset.TryGetProperty("key", out var header)
                ? $"Required, sent as `{Text(header, "header")}: {Text(header, "format")}`{(Text(header, "pair") == null ? "" : " in Base64")}" : "Not used";
            var endpoint = Text(preset, "endpoint") is { } address ? $"`{address}` unless you set another" : $"Required, such as `{Text(preset, "example")}`";
            Assert.Contains($"""
                | Endpoint | {endpoint} |
                | API key asset | {key} |
                | Traces | {Signal("traces")} |
                | Metrics | {Signal("metrics")} |
                | Logs | {Signal("logs")} |

                """.ReplaceLineEndings("\n"), section);
            Assert.All(preset.GetProperty("sources").EnumerateArray(), source => Assert.Contains($"]({source.GetString()})", section));
            if (preset.TryGetProperty("unverified", out var open))
                Assert.All(open.EnumerateArray(), point => Assert.Contains("**Unverified:** " + point.GetString(), section));
            else Assert.DoesNotContain("**Unverified:**", section);
        }
    }
}
