using Super.Extensions;
using Super.Shared;
using UiPath.Activities.Api.Base;

namespace Super.Governance.Activities;

/// <param name="Budgets">The strictest limits of the project and the operator.</param>
/// <param name="Readable">False if one of them is not valid. Super then refuses the calls that it controls.</param>
/// <param name="Directory">Folder for the totals of a process.</param>
/// <param name="Interval">Shortest time between two usage records of a run.</param>
internal sealed record AiUsageSettings(AiCatalog Catalog, IReadOnlyDictionary<string, decimal> Budgets, bool Readable,
    string Directory, TimeSpan Interval)
{
    internal static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(1);
    internal static readonly AiUsageSettings Default =
        new(AiCatalog.Default, AiBudgets.None, true, ProcessUsage.DefaultDirectory, DefaultInterval);

    internal static AiUsageSettings Read(IActivitiesSettingsReader? reader)
    {
        var settings = reader as RunConfiguration ?? new RunConfiguration(reader);
        if (settings.Disabled || settings.Failed) return Default;
        bool readable = true;

        // A user can set a variable for their own account, so it can only tighten the file of the administrator.
        var machine = Budget(() => settings.ResolveMachine(GovernanceSettingKeys.AiBudgetLimit));
        var process = Budget(() => settings.ResolveOperator(GovernanceSettingKeys.AiBudgetLimit));
        var project = Budget(() => settings.ResolveOptional(GovernanceSettingKeys.AiBudget));
        if (!readable)
            RunHealth.Warn("SUPER-D033", "Super could not read an AI budget, so it counts as used up. " +
                "Check Super.Governance.AiBudget and Super.Governance.AiBudgetLimit.");

        // The machine's own limit is no news, but its author has to see where the policy overrides a project.
        if (settings.Central.Rules?.Find(GovernanceSettingKeys.AiBudgetLimit) is { } rule &&
            AiBudgets.Parse(rule.GetRawText()) is var limits && project.Any(item => limits.TryGetValue(item.Key, out decimal limit) && limit < item.Value))
            settings.ReportCapped(GovernanceSettingKeys.AiBudget);

        // With a limit of the operator, a project must not make a known activity free or stop counting it.
        bool limited = machine.Count > 0 || process.Count > 0 || !readable;
        var catalog = Catalog(AiCatalog.Default, () => settings.ResolveOptional(GovernanceSettingKeys.AiCatalog), replace: !limited);
        catalog = Catalog(catalog, () => settings.ResolveOperator(GovernanceSettingKeys.AiCatalogOverride), replace: true);
        string? directory = null;
        try { directory = settings.ResolveOperator(GovernanceSettingKeys.AiUsageDirectory); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { /* The policy of the host refused it. */ }
        return new(catalog, AiBudgets.Strictest(machine, process, project), readable,
            string.IsNullOrWhiteSpace(directory) ? ProcessUsage.DefaultDirectory : directory, DefaultInterval);

        IReadOnlyDictionary<string, decimal> Budget(Func<string?> read)
        {
            try { return AiBudgets.Parse(read()); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                readable = false;
                return AiBudgets.None;
            }
        }

        static AiCatalog Catalog(AiCatalog current, Func<string?> read, bool replace)
        {
            try { return current.With(read(), replace); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                RunHealth.Warn("SUPER-D033", "Super could not read a list of AI activities and uses the other lists. " +
                    "Check Super.Governance.AiCatalog and Super.Governance.AiCatalogOverride.");
                return current;
            }
        }
    }
}
