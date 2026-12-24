using System.Runtime.CompilerServices;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.Diagnostics.Activities;

/// <param name="Enabled">Whether the run counts at all.</param>
/// <param name="Slowest">Length of the list of the slowest activities.</param>
/// <param name="Messages">Whether an exception group shows the filtered message of its first exception.</param>
internal sealed record SummarySettings(bool Enabled, int Slowest = 10, bool Messages = false)
{
    internal const string Prefix = "Super.Diagnostics.RunSummary.";
    internal const int MaxSlowest = 50;
    internal static readonly SummarySettings Off = new(false);
    private static readonly ConditionalWeakTable<RunConfiguration, SummarySettings> Runs = new();

    /// <summary>The settings of one run, read once.</summary>
    internal static SummarySettings For(IActivitiesSettingsReader? settings) =>
        settings is RunConfiguration run ? Runs.GetValue(run, static run => Read(run)) : Read(settings);

    private static SummarySettings Read(IActivitiesSettingsReader? settings)
    {
        try
        {
            // Without a run only the environment and the machine file apply.
            var run = settings as RunConfiguration ?? new RunConfiguration(settings);
            if (run.Disabled || run.Failed) return Off;
            // The summary is on by default, so a missing asset must not fail the settings of the whole run.
            string? Value(string key) => run.ResolveOptional(Prefix + key);
            if (!RecorderSettings.Flag(Value("Enabled") ?? "true")) return Off;
            return new(true, RecorderSettings.Limit(Value("MaxSlowest"), 10, 0, MaxSlowest),
                RecorderSettings.Flag(Value("IncludeMessages")));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "The run summary is disabled. Check its settings.");
            return Off;
        }
    }
}
