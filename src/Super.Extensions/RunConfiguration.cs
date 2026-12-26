using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Shared;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

#pragma warning disable SUPEREXP001
// Never wrap a provider exception. Its message, inner exceptions and Data may include credentials.
internal sealed class ConfigurationFailure(string message) : InvalidOperationException(message)
{
    /// <summary>The host's policy rejected the value. Nothing may then choose another source.</summary>
    internal bool Vetoed { get; init; }
    /// <summary>The machine file requires a capture level, and the run has none that is valid.</summary>
    internal bool LacksLevel { get; init; }
}

/// <summary>One settings view per workflow binding. Providers are consulted only for requested keys.</summary>
internal sealed class RunConfiguration : IActivitiesSettingsReader, IConfigurationResolver, IHttpProfileProvider
{
    HttpProfile IHttpProfileProvider.Profile => OutboundHttp.Resolve(this).Profile;

    internal const string DisableKey = "SUPER_DISABLED";
    internal const string DisableList = "SUPER_DISABLED_EXTENSIONS";
    private const string Connection = "Super.AppInsights.InstrumentationKey";
    private const string ClientSecret = "Super.AppInsights.ClientSecret";
    // The sink depends on this assembly. Collector headers usually carry an API key.
    internal const string OtlpHeaders = "Super.OpenTelemetry.Headers";
    internal const string OtlpApiKey = "Super.OpenTelemetry.ApiKey";
    // So do the forwarder and the audit trail. Their other settings belong to the operator and are not secret.
    internal static readonly HashSet<string> SiemCredentials = new(StringComparer.OrdinalIgnoreCase)
    {
        "Super.Siem.Splunk.Token", "Super.Siem.Sentinel.ClientSecret", "Super.Siem.Sentinel.CertificatePassword"
    };
    internal static readonly HashSet<string> AuditCredentials = new(StringComparer.OrdinalIgnoreCase)
    {
        "Super.Audit.Trail.Azure.ClientSecret", "Super.Audit.Trail.Azure.CertificatePassword",
        "Super.Audit.Trail.Aws.SecretAccessKey", "Super.Audit.Trail.Aws.SessionToken"
    };
    private static readonly Regex WordBoundary = new("(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant);
    private readonly object _gate = new();
    private readonly Dictionary<(string Key, bool Secret, string? Alias), ConfigurationValue?> _values = new();
    private readonly Dictionary<string, string?> _assets;
    private readonly Dictionary<string, string> _inputs;
    private readonly Dictionary<string, SecureString> _credentials;
    private readonly Func<string, string?> _environment;
    private readonly Lazy<IReadOnlyDictionary<string, string>> _machine;
    private readonly IConfigurationAssetProvider? _provider;
    private readonly IConfigurationPolicy? _policy;
    private readonly RunConfigurationState _state;
    private CentralPolicy? _central;
    internal ConfigurationLayers? Layers { get; private init; }
    private readonly HashSet<string> _sensitive, _secrets;
    private readonly HashSet<(string Key, ConfigurationSource Source)> _reported = new();
    private readonly HashSet<string> _disabledTypes = new(StringComparer.Ordinal);
    private volatile ConfigurationFailure? _failure;
    private int _reportedLookupFailure;
    internal RunHealth Health { get; }
    internal IReadOnlyList<string> Sources()
    {
        lock (_gate)
        {
            if (DisabledBy is { } source) return Array.AsReadOnly(new[] { source.ToString() });
            return Array.AsReadOnly(_reported.Select(pair => pair.Source.ToString())
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        }
    }

    private readonly IActivitiesSettingsReader? _hostPrivacy;
    internal IActivitiesSettingsReader? Project { get; }
    internal IExecutorRuntime? Runtime { get; }
    internal bool Bound { get; set; }
    internal bool Disabled { get; }
    internal ConfigurationSource? DisabledBy { get; }
    internal bool Failed => _failure != null;
    /// <summary>Failed only for lack of a required capture level. Load Configuration can still connect and supply it.</summary>
    internal bool AwaitsLevel => _failure is { LacksLevel: true };

    internal RunConfiguration(IActivitiesSettingsReader? project = null, IExecutorRuntime? runtime = null,
        Dictionary<string, string>? inputs = null, Dictionary<string, SecureString>? credentials = null,
        IConfigurationAssetProvider? provider = null, IConfigurationPolicy? policy = null,
        Func<string, string?>? environment = null, Func<IReadOnlyDictionary<string, string>>? machine = null,
        RunConfigurationState? state = null, Func<IActivitiesSettingsReader?>? getProject = null)
    {
        Health = state?.Health ?? new();
        _state = state ?? new();
        _assets = state?.ProviderAssets ?? new(StringComparer.Ordinal);
        _sensitive = state?.SensitiveValues ?? new(StringComparer.Ordinal);
        _secrets = state?.Credentials ?? new(StringComparer.Ordinal);
        Project = project;
        Runtime = runtime;
        _environment = environment ?? Environment.GetEnvironmentVariable;
        _machine = new(machine ?? MachineConfiguration.Read);
        _provider = provider ?? project as IConfigurationAssetProvider;
        _policy = policy ?? project as IConfigurationPolicy;
        _inputs = inputs == null ? new() : new(inputs, StringComparer.Ordinal);
        _credentials = credentials == null ? new() : new(credentials, StringComparer.Ordinal);

        // Only operations can set the switches. No workflow, asset or policy can turn them back on.
        try
        {
            var global = Switch(DisableKey);
            if (global != null)
            {
                if (!bool.TryParse(global.GetValue(), out var disabled))
                    throw new ConfigurationFailure("SUPER_DISABLED must be true or false.");
                if (disabled)
                {
                    Disabled = true;
                    DisabledBy = global.Source;
                    return;
                }
                Report(DisableKey, global.Source);
            }
            if (Switch(DisableList) is { } list)
            {
                _disabledTypes.UnionWith(SettingList.Split(list.GetValue(), typeNames: true));
                Report(DisableList, list.Source);
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            _failure = ex as ConfigurationFailure ?? new ConfigurationFailure("Cannot read trusted machine configuration.");
        }
        // A disabled run returns before consulting the Robot settings API.
        if (getProject != null)
        {
            try
            {
                Project = getProject();
                // Keep host privacy restrictions if the Robot has no settings reader.
                // Don't import host routing, opt-ins or failure thresholds into a Robot job.
                if (Project == null) _hostPrivacy = state?.HostDefaults;
                _provider ??= (Project ?? _hostPrivacy) as IConfigurationAssetProvider;
                _policy ??= (Project ?? _hostPrivacy) as IConfigurationPolicy;
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                _failure ??= new ConfigurationFailure("Could not read the project's configuration.");
            }
        }
    }

    internal RunConfiguration WithLayers(ConfigurationLayers layers, RunConfigurationState state,
        IConfigurationAssetProvider? provider, IConfigurationPolicy? policy)
    {
        if (Bound || Disabled || Failed && !AwaitsLevel || Layers != null || !ReferenceEquals(state.Current, this))
            throw new ConfigurationFailure("Load settings once before initializing Super.");
        var result = Copy(state, layers, provider, policy);
        result.EnsureValid();
        if (result.Disabled) throw new ConfigurationFailure("Super settings are disabled.");
        return result;
    }

    /// <summary>The same sources with a failure state of their own.</summary>
    internal RunConfiguration Copy(RunConfigurationState state) => Copy(state, Layers, null, null);

    private RunConfiguration Copy(RunConfigurationState state, ConfigurationLayers? layers,
        IConfigurationAssetProvider? provider, IConfigurationPolicy? policy) =>
        new(Project, Runtime, _inputs, _credentials, provider ?? _provider, policy ?? _policy,
            _environment, () => _machine.Value, state, () => Project) { Layers = layers };

    private ConfigurationValue? Switch(string name) => FromOperator(name, name);

    private ConfigurationValue? FromOperator(string variable, string key)
    {
        var value = _environment(variable) ?? (StandardVariable(key) is { } alias ? _environment(alias) : null);
        if (value != null) return new(value, ConfigurationSource.Environment);
        return _machine.Value.TryGetValue(key, out value) ? new(value, ConfigurationSource.Machine) : null;
    }

    // A workflow can change the environment of its own process, but not the machine file. A file that names a policy
    // therefore decides alone.
    private string? PolicyOption(string name)
    {
        var key = PolicyOptions.Prefix + name;
        var value = _machine.Value.Keys.Any(static item => item.StartsWith(PolicyOptions.Prefix, StringComparison.OrdinalIgnoreCase))
            ? _machine.Value.TryGetValue(key, out var text) ? new(text, ConfigurationSource.Machine) : null : FromOperator(Variable(key), key);
        if (value != null) lock (_gate) Report(key, value.Source);
        return value?.GetValue();
    }

    /// <summary>The operator's signed policy. The first setting that a policy can contain loads it for the workflow.</summary>
    internal CentralPolicy Central
    {
        get
        {
            if (Volatile.Read(ref _central) is { } known) return known;
            if (Disabled) return CentralPolicy.None;
            lock (_state.PolicyGate)
            {
                // A host can read settings before the Robot is known. Only the Robot can reach Orchestrator and log a problem.
                if (_state.Policy is not { } shared || shared.Central.Kind != null && !shared.Robot && Runtime != null)
                    _state.Policy = shared = (CentralPolicy.Load(this, PolicyOption, OperatorHttp, _state.RetryPolicy), Runtime != null);
                Volatile.Write(ref _central, shared.Central);
                return shared.Central;
            }
        }
    }

    /// <summary>The policy for status and diagnostics. Asking for it never reads it.</summary>
    internal CentralPolicy? LoadedPolicy => Volatile.Read(ref _central);

    // A project could otherwise block the policy with a proxy of its own.
    private HttpProfile OperatorHttp() =>
        OutboundHttp.Resolve(new RunConfiguration(environment: _environment, machine: () => _machine.Value)).Profile;

    /// <summary>The same policy with the operator's settings only. A run whose own settings failed can still report with it.</summary>
    internal RunConfiguration ForOperator() => new(runtime: Runtime, environment: _environment, machine: () => _machine.Value,
        state: new() { Policy = (Central, Runtime != null) }) { Announcing = true };

    /// <summary>The same settings without the failure of this run, to report a policy that blocks it.</summary>
    internal RunConfiguration ForReport()
    {
        var run = Copy(new RunConfigurationState { Policy = (Central, Runtime != null), HostDefaults = _state.HostDefaults });
        run.Announcing = true;
        return run;
    }

    /// <summary>An operator named a policy, whether or not this run can use it. Never reads the policy.</summary>
    internal bool NamesPolicy
    {
        get
        {
            try { return new[] { "Source", "Keys", "FailMode" }.Any(name => PolicyOption(name) != null); }
            catch (InvalidOperationException) { return false; }
        }
    }

    /// <summary>These settings only send the event about a policy that blocks the run.</summary>
    internal bool Announcing { get; set; }

    /// <summary>Log that a rule of the policy lowered what this setting asks for.</summary>
    internal void ReportCapped(string key) => Central.ReportOverride(this, key, null);

    /// <summary>Whether the policy turns this setting on or off, so that no other switch can change it.</summary>
    internal bool Enforces(string key) => Central.Rules?.Find(key) != null;

    // Every way to read a setting ends here, so the policy stands above all sources.
    private ConfigurationValue? Govern(string key, ConfigurationValue? value)
    {
        if (PolicySetting.Find(key) is not { } setting || Central.Rules is not { } rules) return value;
        // The reader refuses this value because of its source. With the source of the policy it would pass.
        if (setting.OperatorOnly && value is { Source: not (ConfigurationSource.Environment or ConfigurationSource.Machine) }) return value;
        var text = value?.GetValue();
        var (result, overrides) = rules.Apply(key, text);
        if (overrides) Central.ReportOverride(this, key, value!.Source.ToString());
        return result == text ? value : new(result!, ConfigurationSource.Policy);
    }

    /// <summary>The value that applies without the policy, or null if the policy does not name the setting.</summary>
    internal string? WithoutPolicy(string key)
    {
        if (!Enforces(key)) return null;
        lock (_gate) return Lookup(key, secret: false, environmentVariable: null)?.GetValue();
    }

    // For settings that authorize output. A workflow, asset or project can neither
    // supply such a value nor hide the operator's by setting the same key.
    internal string? ResolveOperator(string key)
    {
        var result = Govern(key, FromOperator(Variable(key), key));
        if (result == null) return null;
        CheckPolicy(key, result);
        lock (_gate) Report(key, result.Source);
        return result.GetValue();
    }

    // A credential for a destination that ResolveOperator authorized. The operator also chooses where it comes from.
    // Only the value of the asset that the operator names can come from the workflow, and with hostOnly not even that.
    // A missing or unreadable asset throws and costs this one setting. Like every secret, a literal in the machine
    // file is ignored.
    internal string? ResolveOperatorSecret(string key, bool hostOnly = false)
    {
        if (FromOperator(Variable(key), key) is not { } choice) return null;
        lock (_gate)
        {
            var result = Selection(choice.GetValue(), choice.Source, secret: true);
            try
            {
                if (result?.Source == ConfigurationSource.Asset)
                    result = hostOnly ? ReadProvided(result.GetValue()) : ReadAsset(result.GetValue(), secret: true);
            }
            // The text of a host's own exception could repeat the value.
            catch (Exception ex) when (ex is not ConfigurationFailure && !ExceptionGuard.IsFatal(ex))
            {
                throw new ConfigurationFailure("Could not read the asset of a setting.");
            }
            if (result == null) return null;
            Remember(result.GetValue(), credential: true);
            CheckPolicy(key, result);
            Report(key, result.Source);
            return result.GetValue();
        }
    }

    // Diagnostics withhold every text that repeats a remembered value. Every text masks the credentials among them.
    private void Remember(string value, bool credential)
    {
        if (value.Length == 0) return;
        lock (_sensitive)
        {
            _sensitive.Add(value);
            if (credential) _secrets.Add(value);
        }
        if (credential) Secrets.Add(value);
    }

    // An administrator's limit. The environment outranks the machine file elsewhere, so a limit never reads it.
    // An unreadable file throws here, because it must not pass for a file without a limit.
    internal string? ResolveMachine(string key)
    {
        var value = Govern(key, _machine.Value.TryGetValue(key, out var text) ? new(text, ConfigurationSource.Machine) : null);
        if (value != null) lock (_gate) Report(key, value.Source);
        return value?.GetValue();
    }

    /// <summary>Whether the operator limits AI calls. A limit that cannot be read counts, because it refuses calls.</summary>
    internal bool HasAiBudgetLimit
    {
        get
        {
            try
            {
                return !string.IsNullOrWhiteSpace(ResolveMachine(AiUsage.LimitKey)) ||
                    !string.IsNullOrWhiteSpace(ResolveOperator(AiUsage.LimitKey));
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return true; }
        }
    }

    private CaptureLevels? _captureLevels;
    /// <summary>Read once per binding, so an unreadable override logs one warning.</summary>
    internal CaptureLevels CaptureLevels => _captureLevels ??= CaptureLevels.Read(this);

    private bool? _testProfile;
    /// <summary>
    /// Whether the run may fail on purpose and record everything. Read once per binding. Each run that has it on
    /// logs a warning, because the same project can reach production.
    /// </summary>
    internal bool TestProfile
    {
        get
        {
            if (_testProfile is { } known) return known;
            bool on = ProjectSwitch(SuperExtensionsSettingKeys.TestProfile);
            _testProfile = on;
            if (on && Health.Allow("SUPER-D023"))
                DiagnosticLog.Write(Runtime, "SUPER-D023", "The test profile is on. Inject Fault can fail this run on purpose. " +
                    (JobInformation.Read(Runtime).StartedByStudio ? "" : "This run was not started by Studio. ") +
                    "For production, turn off Project Settings > Super Extensions > Test profile and publish again.",
                    TraceEventType.Warning);
            return on;
        }
    }

    // For a setting that is dangerous in production. Only Project Settings can turn it on, where a review sees it.
    // Every other source can turn it off, such as the machine file of a production Robot. Unreadable means off.
    internal bool ProjectSwitch(string key)
    {
        if (Disabled || Failed) return false;
        try
        {
            var value = ResolveCore(key, secret: false, environmentVariable: null, optional: true);
            if (value == null || !bool.Parse(value.GetValue())) return false;
            if (value.Source == ConfigurationSource.Project) return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        if (Health.Allow("SUPER-D013"))
            DiagnosticLog.Write(Runtime, "SUPER-D013", $"{key} stays off. Only Project Settings can turn it on, with the value true.",
                TraceEventType.Warning);
        return false;
    }

    // The literal defaults in the order of Select, for a setting whose selected value cannot be read.
    // The caller must pass the one it uses to CheckPolicy.
    internal IEnumerable<ConfigurationValue> LiteralDefaults(string key)
    {
        if (_machine.Value.TryGetValue(key, out var machine) && !IsReference(machine))
            yield return new(machine, ConfigurationSource.Machine);
        if (Layers?.Defaults.TryGetValue(key, out var file) == true && !IsReference(file.GetValue())) yield return file;
        string? text = null;
        try { if ((Project ?? _hostPrivacy)?.TryGetValue(key, out string setting) == true) text = setting; }
        // The project settings can be the reason for the fallback.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        if (text != null && !IsReference(text)) yield return new(text, ConfigurationSource.Project);
    }

    internal void CheckPolicy(string key, ConfigurationValue value)
    {
        bool allowed;
        try { allowed = _policy?.Allows(key, value) != false; }
        // A policy that cannot decide has not allowed the value.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { allowed = false; }
        if (!allowed) throw new ConfigurationFailure("Configuration policy rejected a setting.") { Vetoed = true };
    }

    // The OpenTelemetry specification treats an empty OTEL_* variable as unset.
    internal string? EnvironmentValue(string name) =>
        _environment(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    internal bool IsDisabled(Type type) => Disabled || Failed || TurnsOff(type.FullName!) ||
        Central.Forbidden.Contains(type.FullName!) || Central.Blocks && !Announcing;
    /// <summary>The same, and log it if the policy is the reason. Without a line its author would only see a missing extension.</summary>
    internal bool Excludes(Type type)
    {
        if (!Disabled && !Failed && !TurnsOff(type.FullName!) && Central.Forbidden.Contains(type.FullName!))
            ReportCapped(SuperExtensionsSettingKeys.AllowedExtensionTypes);
        return IsDisabled(type);
    }
    internal bool HasExclusions => _disabledTypes.Count > 0 || Central.Forbidden.Count > 0;
    /// <summary>The operator's own switch names this type.</summary>
    internal bool TurnsOff(string type) => _disabledTypes.Contains(type);
    internal void EnsureValid()
    {
        if (_failure != null) throw _failure;
    }

    internal void RejectRedaction() =>
        Reject("Invalid redaction policy or credential asset. Check the Super Extensions settings.");

    internal void Reject(string reason, bool lacksLevel = false) => Fail(new(reason) { LacksLevel = lacksLevel });

    // Any other failure is final, so it replaces a missing level.
    private ConfigurationFailure Fail(ConfigurationFailure failure)
    {
        lock (_gate)
        {
            if (!Failed || AwaitsLevel) _failure = failure;
            return _failure!;
        }
    }

    internal static string Variable(string key)
    {
        if (key == Connection) return "SUPER_APPINSIGHTS_CONNECTION_STRING";
        var parts = key.Split('.');
        for (int i = 0; i < parts.Length; i++)
            parts[i] = parts[i] is "AppInsights" or "OpenTelemetry" ? parts[i].ToUpperInvariant() :
                WordBoundary.Replace(parts[i], "_").ToUpperInvariant();
        var name = string.Join("_", parts).Replace('-', '_');
        return name.StartsWith("SUPER_", StringComparison.Ordinal) ? name : "SUPER_" + name;
    }

    public ConfigurationValue? Resolve(string key, bool secret = false, string? environmentVariable = null)
    {
        try { return ResolveCore(key, secret, environmentVariable); }
        catch (ConfigurationFailure)
        {
            // A late lookup can fail after a successful attach. Report outside the
            // resolver lock and never include the key, asset name or provider error.
            if (Bound && Interlocked.Exchange(ref _reportedLookupFailure, 1) == 0 && Health.Allow("SUPER-D004"))
                DiagnosticLog.Write(Runtime, "SUPER-D004",
                    "Super configuration lookup failed. Check the source and retry initialization.",
                    TraceEventType.Warning);
            throw;
        }
    }

    // For a setting with a safe default. A missing asset or a rejected value then costs this one
    // setting and not the configuration of the whole run.
    internal string? ResolveOptional(string key) =>
        ResolveCore(key, secret: false, environmentVariable: null, optional: true)?.GetValue();

    /// <summary>The same settings for one of several destinations. One that cannot be read then costs this destination alone.</summary>
    internal IConfigurationResolver Optional => new OptionalResolver(this);

    private sealed class OptionalResolver(RunConfiguration run) : IConfigurationResolver
    {
        public ConfigurationValue? Resolve(string key, bool secret = false, string? environmentVariable = null) =>
            run.ResolveCore(key, secret, environmentVariable, optional: true);
    }

    private ConfigurationValue? ResolveCore(string key, bool secret, string? environmentVariable, bool optional = false)
    {
        if (key is null || !MachineConfiguration.ValidKey(key) ||
            (environmentVariable != null && !Regex.IsMatch(environmentVariable, @"\A[A-Z][A-Z0-9_]{0,159}\z")))
            throw new ArgumentException("Supply a logical setting key and an optional environment variable name.");
        // A sink may explicitly pass the primary variable as its fallback.
        // That is one selection, including when a loader already validated it.
        if (environmentVariable != null && environmentVariable == Variable(key)) environmentVariable = null;
        environmentVariable = StandardVariable(key) ?? environmentVariable;
        if (Layers?.SecretKeys.Contains(key) == true || key.Equals(ClientSecret, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(OtlpHeaders, StringComparison.OrdinalIgnoreCase) || SiemCredentials.Contains(key) ||
            key.Equals(OtlpApiKey, StringComparison.OrdinalIgnoreCase) ||
            AuditCredentials.Contains(key) ||
            key.Equals(Orchestrator.OrchestratorTokens.SecretKey, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(Orchestrator.OrchestratorTokens.PatKey, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(SuperExtensionsSettingKeys.ProxyPassword, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(SuperExtensionsSettingKeys.RedactionHmacKey, StringComparison.OrdinalIgnoreCase)) secret = true;
        // Reading the policy can take a while and logs, so never do it inside the lock.
        if (PolicySetting.Find(key) != null) _ = Central;
        lock (_gate)
        {
            var request = (key, secret, environmentVariable);
            if (_values.TryGetValue(request, out var cached)) return cached;
            ConfigurationValue? result;
            try
            {
                try { result = Lookup(key, secret, environmentVariable); }
                // The value would not matter. A missing asset must not stop the run and with it the policy.
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && PolicySetting.Find(key) is { Decides: true } && Enforces(key))
                {
                    ReportCapped(key);
                    result = null;
                }
                result = Govern(key, result);
                if (result != null)
                {
                    CheckPolicy(key, result);
                    Report(key, result.Source);
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                var failure = ex as ConfigurationFailure ?? new ConfigurationFailure("Could not resolve a configuration setting.");
                // The capture level has a fallback, and CaptureLevels rejects a run that requires one. A veto is final.
                if (key == SuperExtensionsSettingKeys.CaptureLevel ? !failure.Vetoed : optional) throw failure;
                throw Fail(failure);
            }
            _values.Add(request, result);
            return result;
        }
    }

    // The value of the highest source, before the policy.
    private ConfigurationValue? Lookup(string key, bool secret, string? environmentVariable)
    {
        var choice = Layers?.Selections.TryGetValue(key, out var selected) == true &&
            environmentVariable == StandardVariable(key) && (!secret || Layers.SecretKeys.Contains(key))
            ? selected : Select(key, secret, environmentVariable);
        var result = choice?.Source == ConfigurationSource.Asset ? ReadAsset(choice.GetValue(), secret) : choice;
        if (result == null) return null;
        bool credential = secret || key == Connection || _credentials.ContainsKey(key) ||
            choice!.Source == ConfigurationSource.Asset && _credentials.ContainsKey(choice.GetValue());
        // A capture level is a word such as Errors. Protecting it would withhold unrelated diagnostics.
        if (credential || result.Source == ConfigurationSource.Asset && key != SuperExtensionsSettingKeys.CaptureLevel)
            Remember(result.GetValue(), credential);
        return result;
    }

    private static string? StandardVariable(string key) => key switch
    {
        Connection => "APPLICATIONINSIGHTS_CONNECTION_STRING",
        "Super.Diagnostics.FlightRecorder.Enabled" => "SUPER_FLIGHT_RECORDER",
        "Super.Diagnostics.FailureSnapshot.Enabled" => "SUPER_FAILURE_SNAPSHOT",
        Orchestrator.OrchestratorTokens.PatKey => "SUPER_ORCHESTRATOR_PAT",
        _ => null
    };

    // Choose the source on the workflow thread before asynchronous folder
    // reads. An Asset selection contains only its name until Resolve applies
    // the provider and policy. Never publish this intermediate selection.
    internal string? SelectForLoad(string key)
    {
        try
        {
            var choice = Select(key, Layers!.SecretKeys.Contains(key), StandardVariable(key));
            Layers.Selections.Add(key, choice);
            return choice?.Source == ConfigurationSource.Asset ? choice.GetValue() : null;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Without a selection the next read meets the same failure and can use the fallback.
            if (key == SuperExtensionsSettingKeys.CaptureLevel) return null;
            Layers!.Selections[key] = null;
            throw new ConfigurationFailure("Could not select a configuration source.");
        }
    }

    private ConfigurationValue? Select(string key, bool secret, string? alias)
    {
        var environment = _environment(Variable(key)) ?? (alias == null ? null : _environment(alias));
        if (environment != null) return Selection(environment, ConfigurationSource.Environment, secret);
        if (_credentials.TryGetValue(key, out var credential))
            return new(new NetworkCredential("", credential).Password, ConfigurationSource.Workflow);
        if (_inputs.TryGetValue(key, out var input))
            return Selection(input, ConfigurationSource.Workflow, secret);
        if (Layers?.Overrides.TryGetValue(key, out var explicitValue) == true)
            return Selection(explicitValue, ConfigurationSource.Override, secret);
        if (Layers?.Bindings.TryGetValue(key, out var binding) == true)
            return new(binding, ConfigurationSource.Asset);

        // A named asset is a binding, even when its reference lives in project settings.
        // Machine literals outrank project literals but never outrank an asset binding.
        _machine.Value.TryGetValue(key, out var machine);
        if (IsReference(machine)) return Selection(machine!, ConfigurationSource.Machine, secret);
        var file = Layers?.Defaults.GetValueOrDefault(key);
        if (file != null && IsReference(file.GetValue())) return Selection(file.GetValue(), file.Source, secret);
        string? text = null;
        var reader = Project ?? (key is SuperExtensionsSettingKeys.RedactionPolicy or
            SuperExtensionsSettingKeys.RedactionHmacKey or SuperExtensionsSettingKeys.ActivityRules or
            SuperExtensionsSettingKeys.VolumePolicy or SuperExtensionsSettingKeys.CaptureLevel or
            SuperExtensionsSettingKeys.SensitiveNames or SuperExtensionsSettingKeys.SensitiveTypes or
            SuperExtensionsSettingKeys.MaxValueLength ? _hostPrivacy : null);
        if (reader != null && reader.TryGetValue(key, out string setting)) text = setting;
        if (IsReference(text)) return Selection(text!, ConfigurationSource.Project, secret);
        if (secret) return null;
        if (machine != null) return new(machine, ConfigurationSource.Machine);
        if (file != null) return file;
        if (text != null) return new(text, ConfigurationSource.Project);
        if (reader == null) return null;
        if (reader.TryGetValue(key, out bool boolean)) return new(boolean.ToString(), ConfigurationSource.Project);
        if (reader.TryGetValue(key, out int number)) return new(number.ToString(CultureInfo.InvariantCulture), ConfigurationSource.Project);
        if (reader.TryGetValue(key, out double real)) return new(real.ToString("R", CultureInfo.InvariantCulture), ConfigurationSource.Project);
        // Studio also supports arrays of each scalar type. Serialize a private snapshot
        // and give each caller a new array rather than sharing a mutable project value.
        if (reader.TryGetValue(key, out string[] strings)) return new(JsonSerializer.Serialize(strings), ConfigurationSource.Project);
        if (reader.TryGetValue(key, out int[] integers)) return new(JsonSerializer.Serialize(integers), ConfigurationSource.Project);
        if (reader.TryGetValue(key, out bool[] flags)) return new(JsonSerializer.Serialize(flags), ConfigurationSource.Project);
        if (reader.TryGetValue(key, out double[] doubles)) return new(JsonSerializer.Serialize(doubles), ConfigurationSource.Project);
        return null;
    }

    internal static bool IsReference(string? text) => text?.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) == true;

    internal static string AssetName(string reference) => reference.TrimStart()[6..].Trim();

    private static ConfigurationValue? Selection(string text, ConfigurationSource source, bool secret)
    {
        if (!IsReference(text))
            return !secret || source == ConfigurationSource.Environment ? new(text, source) : null;
        string name = AssetName(text);
        if (name.Length == 0) throw new ConfigurationFailure("An asset reference needs a name.");
        return new(name, ConfigurationSource.Asset);
    }

    private ConfigurationValue ReadAsset(string name, bool secret)
    {
        if (!secret && Layers?.SecretAssets.Contains(name) == true)
            throw new ConfigurationFailure("Declare a credential binding as Secret.");
        if (_credentials.TryGetValue(name, out var credential))
            return new(new NetworkCredential("", credential).Password, ConfigurationSource.Asset);
        if (Layers?.Credentials.TryGetValue(name, out var supplied) == true)
        {
            if (!secret) throw new ConfigurationFailure("Declare a credential binding as Secret.");
            return new(new NetworkCredential("", supplied).Password, ConfigurationSource.Asset);
        }
        if (Layers?.Assets.TryGetValue(name, out var asset) == true)
        {
            if (secret) throw new ConfigurationFailure("Supply credentials through the Credentials input.");
            return new(asset, ConfigurationSource.Asset);
        }
        if (Layers?.FolderAssets.Contains(name) == true)
            throw new ConfigurationFailure("A referenced folder asset is unavailable.");
        if (_inputs.TryGetValue(name, out var input))
        {
            if (secret) throw new ConfigurationFailure("Supply credentials through the Credentials input.");
            return new(input, ConfigurationSource.Asset);
        }

        return ReadProvided(name);
    }

    // Rebinding a standalone reader with workflow inputs keeps the provider cache.
    // Cache absence and provider failures too, without storing exception text.
    private ConfigurationValue ReadProvided(string name)
    {
        lock (_assets)
        {
            // A host can supply settings before the workflow provider is available.
            if (!_assets.TryGetValue(name, out var value) && _provider != null)
            {
                _assets.Add(name, null);
                value = _provider.GetValue(name);
                _assets[name] = value;
            }
            if (value == null) throw new ConfigurationFailure("A referenced configuration asset is unavailable.");
            return new(value, ConfigurationSource.Asset);
        }
    }

    public bool TryGetValue<T>(string key, out T value)
    {
        value = default!;
        if (Resolve(key)?.GetValue() is not { } text) return false;
        if (text is T exact) value = exact;
        else if (typeof(T) == typeof(bool) && bool.TryParse(text, out var boolean)) value = (T)(object)boolean;
        else if (typeof(T) == typeof(int) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            value = (T)(object)number;
        else if (typeof(T) == typeof(double) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real))
            value = (T)(object)real;
        else if (typeof(T) == typeof(string[]) || typeof(T) == typeof(int[]) ||
                 typeof(T) == typeof(bool[]) || typeof(T) == typeof(double[]))
        {
            try
            {
                if (JsonSerializer.Deserialize<T>(text) is not { } items) return false;
                value = items;
            }
            catch (JsonException) { return false; }
        }
        else return false;
        return true;
    }

    internal bool PolicyFailsJob => Central.FailsJob;

    internal bool FailJob()
    {
        // A project must not get rid of what the policy requires by breaking its own settings.
        if (PolicyFailsJob) return true;
        try { return TryGetValue(SuperExtensionsSettingKeys.FailJobOnAttachFailure, out bool fail) && fail; }
        catch (ConfigurationFailure)
        {
            // An unreadable machine file cannot decide its own failure policy.
            return SuperExtensionsSettings.ReadFailJobOnAttachFailure(Project);
        }
    }

    private void Report(string key, ConfigurationSource source)
    {
        if (_reported.Add((key, source)))
            RuntimeScope.LogTo(Runtime, $"configuration {key} from {source}.", TraceEventType.Verbose);
    }

    /// <summary>
    /// Treat a part of a setting as a credential of its own, such as the value in a list of headers. A shorter
    /// part than eight characters is ignored, because a number like "7" would hide unrelated text.
    /// </summary>
    internal void Protect(string part)
    {
        if (part.Length >= 8) Remember(part, credential: true);
    }

    /// <summary>The secret values of this workflow. All its bindings share them, and no other workflow does.</summary>
    internal SecretFingerprints Secrets => _state.Secrets;

    // Bindings of one workflow share these append-only sets. A larger number tells whoever keeps a filtered
    // text to check it again, and to discard it if it was cut before a new value became known.
    internal int SensitiveValueCount
    {
        get { lock (_sensitive) return _sensitive.Count + _secrets.Count + Secrets.Generation; }
    }

    /// <summary>As <see cref="SensitiveValueCount"/>, without the values of ordinary settings.</summary>
    internal int CredentialCount
    {
        get { lock (_sensitive) return _secrets.Count + Secrets.Generation; }
    }

    // Diagnostics withhold every resolved asset value. For data of the workflow itself, check only
    // credentials. An ordinary setting can be as short as "1" and would hide unrelated text.
    // That data passes the redaction of the run afterwards, which masks the secrets of the workflow and keeps the rest.
    // This overload does not look for them, so that the policy can count a text or drop it.
    internal string Scrub(string message, bool credentialsOnly)
    {
        lock (_sensitive)
        {
            foreach (var value in credentialsOnly ? _secrets : _sensitive)
                if (message.Contains(value, StringComparison.Ordinal)) return "Configuration details withheld.";
        }
        return message;
    }

    /// <summary>A diagnostic without the values of settings and without the secrets of the workflow.</summary>
    internal string Scrub(string message) => Secrets.Mask(Scrub(message, credentialsOnly: false));
}
#pragma warning restore SUPEREXP001
