using System.ComponentModel;

namespace Super.Edi.Activities;

/// <summary>Writes X12 interchanges from JSON or tables with correct counts and control numbers.</summary>
[DisplayName("Build X12")]
[Description("Writes X12 interchanges from JSON or tables with correct counts and control numbers.")]
public sealed class BuildX12 : BuildEdiActivity
{
    /// <summary>Creates the activity with its registered name.</summary>
    public BuildX12() : base(EdiFormat.X12) => DisplayName = "Build X12";
}
