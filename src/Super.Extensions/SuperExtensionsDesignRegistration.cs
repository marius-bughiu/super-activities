using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Extensions;

/// <summary>
/// Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds a "Super Extensions" category
/// to Project Settings.
/// </summary>
public sealed class SuperExtensionsDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Registers the Super Extensions project settings in Studio.</summary>
    public void Initialize(IWorkflowDesignApi api)
    {
        var settings = api.Settings;
        Register(settings);
        AnalyzerSettings.Connect(api, settings);
    }

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = SuperExtensionsSettingKeys.Category,
            Header = "Super Extensions",
            Description = "How Super Initialize selects and runs the project's extensions.",
        };
        settings.AddCategory(category);

        settings.AddSetting(category, new SingleValueEditorDescription<int>
        {
            Key = SuperExtensionsSettingKeys.FailureThreshold,
            Label = "Extension failure threshold",
            Description = "An extension whose check or callback fails this many times in a row is disabled for the rest of the run. Super logs callback errors and continues with the other extensions.",
            DefaultValue = ExtensionFailureTracker.DefaultThreshold,
            Validate = value => value >= 1 ? string.Empty : "Enter 1 or more.",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = SuperExtensionsSettingKeys.FailJobOnAttachFailure,
            Label = "Fail the job if Super can't attach",
            Description = "By default the workflow runs without extensions and Super logs one warning. When enabled, Super Initialize throws and the job fails unless a Try Catch handles it.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.AllowedExtensionTypes,
            Label = "Allowed extension types",
            Description = "Enter full extension type names, including the namespace and matching the case exactly. Separate names with commas or semicolons. Leave blank to allow all extensions declared by project dependencies.",
            DefaultValue = string.Empty,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = SuperExtensionsSettingKeys.CaptureOutputArguments,
            Label = "Capture output arguments",
            Description = "By default argument capture sends only inputs. Enabling this setting includes outputs, which can contain data fetched by the activity, such as an asset's value.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.ActivityRules,
            Label = "Activity rules",
            Description = "JSON array of rules matching type, displayName or idRef. The first match wins. With rules, only explicitly listed argument names can pass capture filters. Leave blank for the run defaults.",
            DefaultValue = string.Empty,
            Validate = ActivityRules.Validate,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.VolumePolicy,
            Label = "Volume policy",
            Description = "JSON filters, sampling and limits for automatic activity telemetry, or asset:Name. By default Super keeps the root and ten slowest activities on routine successful runs and skips nested Sequence containers.",
            DefaultValue = string.Empty,
            Validate = VolumePolicy.Validate,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = SuperExtensionsSettingKeys.TraceIdFromJobKey,
            Label = "Trace ID from job key",
            Description = "By default a job that does not continue a caller's trace uses its job key without hyphens as the trace ID. Turn this off for a random ID. Then the workflow instances of one job have separate traces unless a caller supplies one.",
            DefaultValue = true,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.AutomaticAttach,
            Label = "Automatic attach",
            Description = "When a workflow without Super Initialize attaches by itself. It must contain an activity of a package that uses Super Extensions, such as Super Scope or Track Event. Linked needs a trace context from the caller in the in_TraceParent argument. Always attaches every such workflow. Never attaches none.",
            DefaultValue = nameof(AutomaticAttach.Linked),
            Validate = value => SuperExtensionsSettings.TryParseAutomaticAttach(value ?? string.Empty, out _)
                ? string.Empty : "Enter Linked, Always or Never.",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.CaptureLevel,
            Label = "Capture level override",
            Description = "Inherit, Off, Summary, Errors, Span or Span+Arguments for every activity, or asset:Name to change it without publishing. It takes precedence over Set Capture Level and Activity rules. Leave blank for routine runs.",
            DefaultValue = string.Empty,
            Validate = CaptureLevels.Validate,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = SuperExtensionsSettingKeys.TestProfile,
            Label = "Test profile",
            Description = "For test runs only. Inject Fault raises its faults and the flight recorder keeps the whole run. Every run with this setting logs a warning. Turn it off before you publish a production process.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.OutboundHttp,
            Label = "Outbound HTTP",
            Description = "JSON for proxy mode, bypass hosts, TLS certificates and timeouts, or asset:Name. Never include a password. Blank uses system proxy and trust settings.",
            DefaultValue = string.Empty,
            Validate = OutboundSettings.Validate,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.ProxyPassword,
            Label = "Proxy credential asset",
            Description = "For explicit proxy authentication enter only asset:Name. Supply the actual password through a credential provider or the Credentials input.",
            DefaultValue = string.Empty,
            Validate = value => string.IsNullOrWhiteSpace(value) || RedactionSettings.IsAsset(value)
                ? string.Empty : "Enter only asset:Name.",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.RedactionPolicy,
            Label = "Redaction policy",
            Description = "JSON privacy policy or asset:Name. Use allowListOnly with Activity rules for regulated arguments. Leave blank for built-in masking.",
            DefaultValue = string.Empty,
            Validate = RedactionSettings.Validate,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.RedactionHmacKey,
            Label = "Redaction credential asset",
            Description = "For hmac mode enter only asset:Name. Supply the actual key through a credential provider or the Credentials input.",
            DefaultValue = string.Empty,
            Validate = value => string.IsNullOrWhiteSpace(value) || RedactionSettings.IsAsset(value)
                ? string.Empty : "Enter only asset:Name.",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = SuperExtensionsSettingKeys.AiPreviews,
            Label = "AI text previews",
            Description = "Adds up to 256 redacted characters of the input and the output to each AI record. Redaction can miss personal data. Off by default.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.SensitiveNames,
            Label = "More sensitive names",
            Description = "Comma-separated name fragments to treat as secrets, in addition to password, pwd, secret, token, key, credential, authorization and cookie. An argument or property whose name contains one is never sent.",
            DefaultValue = string.Empty,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SuperExtensionsSettingKeys.SensitiveTypes,
            Label = "More sensitive types",
            Description = "Comma-separated full type names whose values are never sent, in addition to SecureString, credentials, certificates, streams, delegates and byte arrays. A generic type also matches by its name with its parameter count, such as MyCompany.Envelope`1.",
            DefaultValue = string.Empty,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<int>
        {
            Key = SuperExtensionsSettingKeys.MaxValueLength,
            Label = "Longest value sent",
            Description = "Longer argument and property values are cut to this many characters and marked as truncated.",
            DefaultValue = ValueRedaction.DefaultMaxLength,
            Validate = value => value >= 1 ? string.Empty : "Enter 1 or more.",
        });
    }
}
