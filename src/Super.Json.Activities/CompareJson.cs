using System.Activities;
using System.ComponentModel;

namespace Super.Json.Activities;

/// <summary>Compares two JSON documents by meaning and lists every difference with a JSON Pointer.</summary>
[DisplayName("Compare JSON")]
[Description("Compares two JSON documents by meaning and lists added, removed and changed values.")]
public sealed class CompareJson : CodeActivity
{
    internal const string ExpectedDescription = "Document before the change, as JSON text, a JToken or a string-keyed dictionary.";
    internal const string ActualDescription = "Document after the change, as JSON text, a JToken or a string-keyed dictionary.";
    internal const string IgnoredPathsDescription = "Values to leave out. Use JSON Pointers such as /updatedAt or JSONPath such as $..updatedAt.";
    internal const string IgnoreArrayOrderDescription = "Compare arrays as unordered collections, at every level. Off by default.";
    internal const string AreEqualDescription = "True if there is no difference outside the ignored paths.";
    internal const string DifferencesDescription = "Pointer, kind, expected value and actual value of each difference. The values can be sensitive.";

    /// <summary>Creates the activity with its registered name.</summary>
    public CompareJson() => DisplayName = "Compare JSON";

    /// <summary>The expected document.</summary>
    [RequiredArgument, Description(ExpectedDescription)]
    public InArgument<object> Expected { get; set; } = new();

    /// <summary>The actual document.</summary>
    [RequiredArgument, Description(ActualDescription)]
    public InArgument<object> Actual { get; set; } = new();

    /// <summary>Paths to leave out.</summary>
    [Description(IgnoredPathsDescription)]
    public InArgument<IEnumerable<string>> IgnoredPaths { get; set; } = new();

    /// <summary>Ignore the order of array items. Defaults to false.</summary>
    [Description(IgnoreArrayOrderDescription)]
    public InArgument<bool> IgnoreArrayOrder { get; set; } = false;

    /// <summary>Whether the documents are equal.</summary>
    [Description(AreEqualDescription)]
    public OutArgument<bool> AreEqual { get; set; } = new();

    /// <summary>All differences in document order.</summary>
    [Description(DifferencesDescription)]
    public OutArgument<JsonDifference[]> Differences { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var differences = JsonComparer.Compare(Expected.Get(context), Actual.Get(context), new()
        {
            IgnoredPaths = IgnoredPaths.Get(context) ?? [],
            IgnoreArrayOrder = IgnoreArrayOrder.Get(context)
        });
        AreEqual.Set(context, differences.Length == 0);
        Differences.Set(context, differences);
    }
}
