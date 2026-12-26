using System.ComponentModel;

namespace Super.Edi.Activities;

/// <summary>Reads X12 interchanges as JSON or tables and checks delimiters, counts and control numbers.</summary>
[DisplayName("Parse X12")]
[Description("Reads X12 interchanges as JSON or tables and checks delimiters, counts and control numbers.")]
public sealed class ParseX12 : ParseEdiActivity
{
    /// <summary>Creates the activity with its registered name.</summary>
    public ParseX12() : base(EdiFormat.X12) => DisplayName = "Parse X12";
}
