using System.Activities;

namespace UiPath.Testing.Activities;

// Has the name, assembly name and the used properties of the activity in UiPath.Testing.Activities 26.10.0, read from
// the metadata of that package. It keeps the results for the test and cannot report to Test Manager.
public sealed class VerifyExpression : CodeActivity
{
    public static AsyncLocal<List<(bool Result, string Message)>?> Results { get; } = new();

    [RequiredArgument]
    public InArgument<bool> Expression { get; set; } = null!;
    public InArgument<string> OutputMessageFormat { get; set; } = null!;
    public InArgument<string> AlternativeVerificationTitle { get; set; } = null!;
    public InArgument<bool> ContinueOnFailure { get; set; } = null!;
    public OutArgument<bool> Result { get; set; } = null!;

    protected override void Execute(CodeActivityContext context)
    {
        bool passed = Expression.Get(context);
        Results.Value?.Add((passed, OutputMessageFormat?.Get(context) ?? ""));
        Result?.Set(context, passed);
    }
}
