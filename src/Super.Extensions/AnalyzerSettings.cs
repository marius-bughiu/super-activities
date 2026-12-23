using System.Runtime.CompilerServices;
using System.Text.Json;
using Super.Shared;
using UiPath.Activities.Api.Base;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Analyzer.Models;

namespace Super.Extensions;

// Inspect only saved project defaults. A runtime resolver could read environment overrides
// or dereference a credential asset, neither of which belongs in Workflow Analyzer.
internal static class AnalyzerSettings
{
    // Both Studio callbacks can arrive in either order. Never use a reader
    // from a different analyzer session or keep a closed service alive.
    private static readonly ConditionalWeakTable<IAnalyzerConfigurationService, IActivitiesSettingsReader> Readers = new();

    internal static void Connect(IWorkflowDesignApi api, IActivitiesSettingsReader settings)
    {
        try
        {
            if (api.WorkflowAnalyzerConfigService is { } service) Readers.AddOrUpdate(service, settings);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Some hosts register editors but do not expose an analyzer service.
        }
    }

    internal static IActivitiesSettingsReader? For(IAnalyzerConfigurationService service) =>
        Readers.TryGetValue(service, out var reader) ? reader : null;

    // Keep the sinks' keys here because each sink depends on this assembly.
    private static readonly string[] SensitiveKeys =
    [
        "Super.AppInsights.InstrumentationKey",
        "Super.AppInsights.ClientSecret",
        RunConfiguration.OtlpHeaders,
        SuperExtensionsSettingKeys.ProxyPassword,
        SuperExtensionsSettingKeys.RedactionHmacKey,
        Orchestrator.OrchestratorTokens.SecretKey,
        Orchestrator.OrchestratorTokens.PatKey
    ];

    internal static bool HasStoredValue(IActivitiesSettingsReader? settings)
    {
        if (settings == null) return false;
        foreach (var key in SensitiveKeys)
        {
            if (!TryRead(settings, key, out string text)) continue;
            // Keep the value local and avoid copying or reporting any part of it.
            var value = text.AsSpan().Trim();
            if (value.IsEmpty) continue;
            if (value.StartsWith("asset:", StringComparison.OrdinalIgnoreCase) && value.Length > "asset:".Length)
                continue;
            return true;
        }
        return false;
    }

    internal static bool CaptureNeedsReview(IActivitiesSettingsReader? settings, Func<bool> hasSensitiveActivity)
    {
        bool Captures(string sink) => Flag(settings, sink + ".CaptureArguments", false) && Flag(settings, sink + ".Enabled", true);
        if (settings == null || !Captures("Super.AppInsights") && !Captures("Super.OpenTelemetry")) return false;
        if (hasSensitiveActivity()) return true;

        // A nonempty rule set denies unlisted arguments even on unmatched activities.
        // With allowListOnly, an empty rule set denies all arguments.
        try
        {
            if (TryRead(settings, SuperExtensionsSettingKeys.ActivityRules, out string rules) &&
                !string.IsNullOrWhiteSpace(rules) && !RedactionSettings.IsAsset(rules) &&
                ActivityRules.Parse(rules) != ActivityRules.Empty) return false;

            if (!TryRead(settings, SuperExtensionsSettingKeys.RedactionPolicy, out string policy) ||
                string.IsNullOrWhiteSpace(policy) || RedactionSettings.IsAsset(policy)) return true;

            // Inspect the switch without creating detectors or obtaining an HMAC key.
            using var document = JsonDocument.Parse(policy, new JsonDocumentOptions { MaxDepth = 2 });
            return !document.RootElement.TryGetProperty("allowListOnly", out var flag) ||
                flag.ValueKind != JsonValueKind.True;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // A malformed policy cannot establish an allow-list. Keep parser details private.
            return true;
        }
    }

    internal static bool IsSensitive(IActivityModel activity) =>
        Placement.TypeName(activity.Type) is
            "UiPath.Core.Activities.GetRobotCredential" or "UiPath.Core.Activities.SetCredential" or
            "UiPath.Core.Activities.GetSecret" or "UiPath.Core.Activities.SetSecret" or
            "UiPath.Credentials.Activities.GetSecureCredential" or "UiPath.Credentials.Activities.RequestCredential" or
            "UiPath.Credentials.Activities.AddCredential" or "UiPath.Credentials.Activities.DeleteCredential" or
            "UiPath.System.GetUsernamePasswordX" ||
        AnalyzerModels.LiteralBoolean(activity, "Private") == true ||
        activity.DisplayName?.StartsWith("Private:", StringComparison.OrdinalIgnoreCase) == true;

    private static bool Flag(IActivitiesSettingsReader settings, string key, bool fallback)
    {
        if (TryRead(settings, key, out bool value)) return value;
        return TryRead(settings, key, out string text) && bool.TryParse(text, out value) ? value : fallback;
    }

    private static bool TryRead<T>(IActivitiesSettingsReader settings, string key, out T value)
    {
        try { return settings.TryGetValue(key, out value); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // An unavailable setting must not disclose a reader's diagnostics or hide later keys.
            value = default!;
            return false;
        }
    }
}
