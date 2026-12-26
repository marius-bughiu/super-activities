using System.Activities;
using System.Activities.Tracking;
using System.Net;
using System.Security;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // The activities of this workflow that read a secret, with the names of their inputs. Rebuilt for new settings.
    private Dictionary<Activity, (string Kind, HashSet<string> Inputs)>? _secretSteps;
    private bool _warnedAboutSecrets, _warnedAboutMap;

    // Before any extension sees this record, and also if no extension asks for arguments. The values go nowhere else.
    private void RememberSecrets(ActivityStateRecord record, Activity activity)
    {
        if (IsCode || Configuration is not { Disabled: false } run) return;
        try
        {
            _secretSteps ??= FindSecretSteps(run);
            if (record.State != ActivityStates.Closed || !_secretSteps.TryGetValue(activity, out var step)) return;
            var live = new ActivityStateRecord(record.InstanceId, record.RecordNumber, record.Activity, record.State);
            foreach (var (name, value) in live.Arguments)
                if (!step.Inputs.Contains(name) && HoldsSecret(step.Kind, name, value)) run.Secrets.Add(value);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { Failures.RecordDispatcherFailure("secret values", ex); }
    }

    // A text asset is usually an address or a queue name. Hiding it everywhere would make telemetry useless.
    private static bool HoldsSecret(string kind, string name, object? value) => value switch
    {
        SecureString or NetworkCredential => true,
        string => kind == SecurityActivityMap.Secret || kind == SecurityActivityMap.Credential &&
            !name.Contains("user", StringComparison.OrdinalIgnoreCase) && !name.Contains("name", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private Dictionary<Activity, (string, HashSet<string>)> FindSecretSteps(RunConfiguration run)
    {
        var map = SecurityActivityMap.Default;
        try { map = SecurityActivityMap.Parse(run.ResolveOptional(SecurityActivityMap.SettingKey)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // The security events and the audit trail read the map only if an operator turned them on.
            if (!_warnedAboutMap) RunHealth.Warn("SUPER-D055", $"{SecurityActivityMap.SettingKey} is not valid or cannot be read. " +
                "Super does not mask the secrets of activities that only this map names.");
            _warnedAboutMap = true;
        }

        var rules = Policy.Rules;
        var steps = new Dictionary<Activity, (string, HashSet<string>)>(ReferenceEqualityComparer.Instance);
        foreach (var item in EnsureMap().Values)
            if (map.SecretKind(SecurityActivityMap.TypeName(item.Activity.GetType()),
                rules.SelectSecurityEvents ? rules.For(item.Activity).SecurityEvent : null) is { } kind)
                steps[item.Activity] = (kind, CapturePolicy.InputNames(item.Activity));
        return steps;
    }

    private void WarnAboutSecrets()
    {
        if (Configuration?.Secrets is not { IsEmpty: false } secrets) return;
        while (secrets.TakeReport() is { } place)
            RunHealth.Warn("SUPER-D053", $"Super masked a secret value in {place}. Other logs can still contain it.");
        if (!secrets.Overflowed || _warnedAboutSecrets) return;
        _warnedAboutSecrets = true;
        RunHealth.Warn("SUPER-D054", $"This run read more than {SecretFingerprints.MaxValues} secret values. Super masks only the last {SecretFingerprints.MaxValues}.");
    }
}
