using System.ComponentModel;

namespace Super.Edi.Activities;

/// <summary>Reads EDIFACT interchanges as JSON or tables and checks delimiters, counts and control numbers.</summary>
[DisplayName("Parse EDIFACT")]
[Description("Reads EDIFACT interchanges as JSON or tables and checks delimiters, counts and control numbers.")]
public sealed class ParseEdifact : ParseEdiActivity
{
    /// <summary>Creates the activity with its registered name.</summary>
    public ParseEdifact() : base(EdiFormat.Edifact) => DisplayName = "Parse EDIFACT";
}
