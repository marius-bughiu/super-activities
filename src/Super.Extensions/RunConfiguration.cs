using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

#pragma warning disable SUPEREXP001
// Never wrap a provider exception. Its message, inner exceptions and Data may include credentials.
internal sealed class ConfigurationFailure(string message) : InvalidOperationException(message);

/// <summary>One settings view per workflow binding. Providers are consulted only for requested keys.</summary>
internal sealed class RunConfiguration : IActivitiesSettingsReader, IConfigurationResolver, IHttpProfileProvider
{
    HttpProfile IHttpProfileProvider.Profile => OutboundHttp.Resolve(this).Profile;

    internal const string DisableKey = "SUPER_DISABLED";
    internal const string DisableList = "SUPER_DISABLED_EXTENSIONS";
    private const string Connection = "Super.AppInsights.InstrumentationKey";
    private const string ClientSecret = "Super.AppInsights.ClientSecret";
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
    private readonly HashSet<string> _sensitive;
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

    internal RunConfiguration(IActivitiesSettingsReader? project = null, IExecutorRuntime? runtime = null,
        Dictionary<string, string>? inputs = null, Dictionary<string, SecureString>? credentials = null,
        IConfigurationAssetProvider? provider = null, IConfigurationPolicy? policy = null,
        Func<string, string?>? environment = null, Func<IReadOnlyDictionary<string, string>>? machine = null,
        RunConfigurationState? state = null, Func<IActivitiesSettingsReader?>? getProject = null)
    {
        Health = state?.Health ?? new();
        _assets = state?.ProviderAssets ?? new(StringComparer.Ordinal);
        _sensitive = state?.SensitiveValues ?? new(StringComparer.Ordinal);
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
                _disabledTypes.UnionWith(SuperExtensionsSettings.SplitList(list.GetValue(), typeNames: true));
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

    private ConfigurationValue? Switch(string name)
    {
        if (_environment(name) is { } value) return new(value, ConfigurationSource.Environment);
        return _machine.Value.TryGetValue(name, out value) ? new(value, ConfigurationSource.Machine) : null;
    }

    internal bool IsDisabled(Type type) => Disabled || Failed || _disabledTypes.Contains(type.FullName!);
    internal bool HasExclusions => _disabledTypes.Count > 0;
    internal void EnsureValid()
    {
        if (_failure != null) throw _failure;
    }

    internal void RejectRedaction()
    {
        lock (_gate) _failure ??= new ConfigurationFailure(
            "Invalid redaction policy or credential asset. Check the Super Extensions settings.");
    }

    internal static string Variable(string key)
    {
        if (key == Connection) return "SUPER_APPINSIGHTS_CONNECTION_STRING";
        var parts = key.Split('.');
        for (int i = 0; i < parts.Length; i++)
            parts[i] = parts[i] == "AppInsights" ? "APPINSIGHTS" : WordBoundary.Replace(parts[i], "_").ToUpperInvariant();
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

    private ConfigurationValue? ResolveCore(string key, bool secret, string? environmentVariable)
    {
        if (key is null || !MachineConfiguration.ValidKey(key) ||
            (environmentVariable != null && !Regex.IsMatch(environmentVariable, @"\A[A-Z][A-Z0-9_]{0,159}\z")))
            throw new ArgumentException("Supply a logical setting key and an optional environment variable name.");
        if (key == Connection) environmentVariable = "APPLICATIONINSIGHTS_CONNECTION_STRING";
        if (key.Equals(ClientSecret, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(Orchestrator.OrchestratorTokens.SecretKey, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(Orchestrator.OrchestratorTokens.PatKey, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(SuperExtensionsSettingKeys.ProxyPassword, StringComparison.OrdinalIgnoreCase) ||
            key.Equals(SuperExtensionsSettingKeys.RedactionHmacKey, StringComparison.OrdinalIgnoreCase)) secret = true;
        lock (_gate)
        {
            var request = (key, secret, environmentVariable);
            if (_values.TryGetValue(request, out var cached)) return cached;
            ConfigurationValue? result;
            try
            {
                result = Read(key, secret, environmentVariable);
                if (result != null)
                {
                    if ((secret || key == Connection || result.Source == ConfigurationSource.Asset ||
                         _credentials.ContainsKey(key)) && result.GetValue().Length > 0)
                    {
                        lock (_sensitive) _sensitive.Add(result.GetValue());
                    }
                    if (_policy?.Allows(key, result) == false)
                        throw new ConfigurationFailure("Configuration policy rejected a setting.");
                    Report(key, result.Source);
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                _failure ??= ex as ConfigurationFailure ?? new ConfigurationFailure("Could not resolve a configuration setting.");
                throw _failure;
            }
            _values.Add(request, result);
            return result;
        }
    }

    private ConfigurationValue? Read(string key, bool secret, string? alias)
    {
        var environment = _environment(Variable(key)) ?? (alias == null ? null : _environment(alias));
        if (environment != null) return Expand(environment, ConfigurationSource.Environment, secret);
        if (_credentials.TryGetValue(key, out var credential))
            return new(new NetworkCredential("", credential).Password, ConfigurationSource.Workflow);
        if (_inputs.TryGetValue(key, out var input))
            return Expand(input, ConfigurationSource.Workflow, secret);

        // A named asset is a binding, even when its reference lives in project settings.
        // Machine literals outrank project literals but never outrank an asset binding.
        _machine.Value.TryGetValue(key, out var machine);
        if (IsReference(machine)) return Expand(machine!, ConfigurationSource.Machine, secret);
        string? text = null;
        var reader = Project ?? (key is SuperExtensionsSettingKeys.RedactionPolicy or
            SuperExtensionsSettingKeys.RedactionHmacKey or SuperExtensionsSettingKeys.ActivityRules or
            SuperExtensionsSettingKeys.VolumePolicy or
            SuperExtensionsSettingKeys.SensitiveNames or SuperExtensionsSettingKeys.SensitiveTypes or
            SuperExtensionsSettingKeys.MaxValueLength ? _hostPrivacy : null);
        if (reader != null && reader.TryGetValue(key, out string setting)) text = setting;
        if (IsReference(text)) return Expand(text!, ConfigurationSource.Project, secret);
        if (secret) return null;
        if (machine != null) return new(machine, ConfigurationSource.Machine);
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

    private static bool IsReference(string? text) => text?.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) == true;

    private ConfigurationValue? Expand(string text, ConfigurationSource source, bool secret)
    {
        if (!IsReference(text))
            return !secret || source == ConfigurationSource.Environment ? new(text, source) : null;
        string name = text.TrimStart()[6..].Trim();
        if (name.Length == 0) throw new ConfigurationFailure("An asset reference needs a name.");
        if (_credentials.TryGetValue(name, out var credential))
            return new(new NetworkCredential("", credential).Password, ConfigurationSource.Asset);
        if (_inputs.TryGetValue(name, out var input))
        {
            if (secret) throw new ConfigurationFailure("Supply credentials through the Credentials input.");
            return new(input, ConfigurationSource.Asset);
        }

        // Rebinding a standalone reader with workflow inputs keeps the provider cache.
        // Cache absence and provider failures too, without storing exception text.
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

    internal bool FailJob()
    {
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

    internal string Scrub(string message)
    {
        lock (_sensitive)
        {
            foreach (var value in _sensitive)
                if (message.Contains(value, StringComparison.Ordinal)) return "Configuration details withheld.";
            return message;
        }
    }
}
#pragma warning restore SUPEREXP001
