using System.Activities;
using Super.Extensions;

namespace Super.CodingAgents.Activities;

/// <summary>The most that the project, or the operator of the machine, permits to an agent.</summary>
internal static class AccessPolicy
{
    private static readonly string[] Levels = ["Off", nameof(CodingAgentAccess.ReadOnly), nameof(CodingAgentAccess.EditFiles)];

    internal static string Validate(string? text) =>
        text?.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) == true || Rank(text) >= 0
            ? string.Empty : "Use Off, ReadOnly or EditFiles.";

    /// <summary>0 for Off up to 2 for EditFiles. Blank is ReadOnly, and an unknown text is -1.</summary>
    private static int Rank(string? text) => string.IsNullOrWhiteSpace(text) ? 1
        : Array.FindIndex(Levels, level => level.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase));

    internal static void Demand(ActivityContext context, CodingAgentAccess access)
    {
        // Another number would rank below ReadOnly and pass a limit of Off.
        if (!Enum.IsDefined(access)) throw new CodingAgentException("Choose Read only or Edit files as the access.");
        if (SuperExtensions.SettingsForRun(context) is not RunConfiguration run || run.Disabled)
            throw new CodingAgentException("The coding agent activities cannot read their settings while SUPER_DISABLED turns off the settings of Super.");
        // Such an operator permits no run without the policy. Super Initialize fails the job, but not every workflow has one.
        if (run.Central.Blocks)
            throw new CodingAgentException($"There is no valid signed policy ({run.Central.Reason}), and Super.Policy.FailMode does not permit a run without one.");
        string? text;
        try { text = run.ResolveOptional(CodingAgentSettingKeys.MaxAccess); }
        catch (Exception error) when (!ExceptionGuard.IsFatal(error))
        {
            throw new CodingAgentException($"Cannot read the limit for coding agents. Check the source of {CodingAgentSettingKeys.MaxAccess}.");
        }
        int limit = Rank(text);
        if (limit < 0) throw new CodingAgentException($"The setting \"Most access\" ({CodingAgentSettingKeys.MaxAccess}) needs Off, ReadOnly or EditFiles.");
        if ((int)access + 1 > limit)
            throw new CodingAgentNotAllowedException(limit == 0
                ? $"Coding agents are off for this project or machine ({CodingAgentSettingKeys.MaxAccess})."
                : "This project does not permit an agent to change files. Nothing was started. Set Project Settings > Coding Agents > Most access " +
                    $"({CodingAgentSettingKeys.MaxAccess}) to EditFiles.");
    }
}
