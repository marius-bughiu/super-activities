using System.ComponentModel;

namespace Super.Edi.Activities;

/// <summary>Writes EDIFACT interchanges from JSON or tables with correct counts and control numbers.</summary>
[DisplayName("Build EDIFACT")]
[Description("Writes EDIFACT interchanges from JSON or tables with correct counts and control numbers.")]
public sealed class BuildEdifact : BuildEdiActivity
{
    /// <summary>Creates the activity with its registered name.</summary>
    public BuildEdifact() : base(EdiFormat.Edifact) => DisplayName = "Build EDIFACT";
}
