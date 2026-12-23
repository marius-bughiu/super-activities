using System.Runtime.Serialization;

namespace Super.Activities;

/// <summary>One problem found by Validate Arguments or Validate Data Table.</summary>
/// <param name="Field">Name of the argument, variable or column.</param>
/// <param name="Row">Position of the row, starting at 1 for the first data row. Null for arguments and for the column itself.</param>
/// <param name="Rule">Name of the failed rule. A column can also be missing or extra.</param>
/// <param name="Message">What is wrong. Leaves out the value unless Include rejected values is on.</param>
[DataContract]
public sealed record DataValidationError(
    [property: DataMember] string Field,
    [property: DataMember] int? Row,
    [property: DataMember] string Rule,
    [property: DataMember] string Message)
{
    internal const string ExtraColumn = "extra";

    /// <summary>
    /// The problem on one line, such as <c>Row 2 "Amount" [number] The value must be a number.</c>
    /// Leaves out the name of an extra column, which comes from the table like a value.
    /// </summary>
    public override string ToString() => Row is { } row ? $"Row {row} {Reason}" : Reason;

    // A column name can contain line breaks. Keep each problem on its own line of a log entry.
    internal string Reason => $"{(Rule == ExtraColumn ? "" : ValueText.Describe(Field) + " ")}[{Rule}] {Message}";
}
