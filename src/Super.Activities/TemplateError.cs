using System.Runtime.Serialization;

namespace Super.Activities;

/// <summary>One problem in a template.</summary>
/// <param name="File">Path of the template file below the project folder, or null for a template without a file.</param>
/// <param name="Line">Line of the tag or text, starting at 1.</param>
/// <param name="Column">Position of the tag or text in its line, starting at 1.</param>
/// <param name="Message">What is wrong. It can contain names from the template but no values of the data.</param>
[DataContract]
public sealed record TemplateError(
    [property: DataMember] string? File,
    [property: DataMember] int Line,
    [property: DataMember] int Column,
    [property: DataMember] string Message)
{
    /// <summary>The problem on one line, such as <c>Line 3, column 5: "Customer" is not in the data.</c></summary>
    public override string ToString() => $"{(File is null ? "Line" : File + ", line")} {Line}, column {Column}: {Message}";
}
