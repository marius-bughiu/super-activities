using System.Activities;
using System.Activities.Statements;
using System.Data;

namespace Super.Activities.Tests;

/// <summary>Runs a validation step inside a Try Catch and reads its outputs afterwards, as a workflow would.</summary>
internal sealed class ValidationRun
{
    internal Exception? Failure { get; private set; }
    internal bool IsValid { get; private set; }
    internal DataValidationError[] Errors { get; private set; } = [];
    internal DataTable ValidRows { get; private set; } = new();
    internal DataTable ErrorRows { get; private set; } = new();

    // The problems without the text that includes a value or explains a rule.
    internal string[] Failed => Array.ConvertAll(Errors, error => $"{error.Row}{(error.Row == null ? "" : " ")}{error.Field} {error.Rule}");

    internal static ValidationRun Of(ValidateArguments step, params Variable[] variables)
    {
        var (isValid, errors) = (new Variable<bool>(), new Variable<DataValidationError[]>());
        (step.IsValid, step.Errors) = (isValid, errors);
        var run = new ValidationRun();
        run.Invoke(step, [.. variables, isValid, errors], Keep(isValid, value => run.IsValid = value), Keep(errors, value => run.Errors = value));
        return run;
    }

    internal static ValidationRun Of(DataTable table, Dictionary<string, InArgument<string>> rules, Action<ValidateDataTable>? configure = null)
    {
        var step = new ValidateDataTable { DataTable = new InArgument<DataTable>(_ => table), Rules = rules };
        configure?.Invoke(step);
        var (isValid, errors) = (new Variable<bool>(), new Variable<DataValidationError[]>());
        var (valid, invalid) = (new Variable<DataTable>(), new Variable<DataTable>());
        (step.IsValid, step.Errors, step.ValidRows, step.ErrorRows) = (isValid, errors, valid, invalid);
        var run = new ValidationRun();
        run.Invoke(step, [isValid, errors, valid, invalid], Keep(isValid, value => run.IsValid = value), Keep(errors, value => run.Errors = value),
            Keep(valid, value => run.ValidRows = value), Keep(invalid, value => run.ErrorRows = value));
        return run;
    }

    private void Invoke(Activity step, Variable[] variables, params Activity[] read)
    {
        var failure = new DelegateInArgument<Exception>();
        var workflow = new Sequence
        {
            Activities =
            {
                new TryCatch
                {
                    Try = step,
                    Catches =
                    {
                        new Catch<Exception>
                        {
                            Action = new ActivityAction<Exception>
                            {
                                Argument = failure,
                                Handler = new Capture<Exception> { Value = failure, Keep = error => Failure = error }
                            }
                        }
                    }
                }
            }
        };
        foreach (var variable in variables) workflow.Variables.Add(variable);
        foreach (var activity in read) workflow.Activities.Add(activity);
        WorkflowInvoker.Invoke(workflow, Job.Limit);
    }

    private static Capture<T> Keep<T>(Variable<T> variable, Action<T> keep) => new() { Value = variable, Keep = keep };
}

/// <summary>Hands a value of the workflow to the test.</summary>
internal sealed class Capture<T> : CodeActivity
{
    public InArgument<T> Value { get; set; } = new();
    internal Action<T>? Keep { get; init; }
    protected override void Execute(CodeActivityContext context) => Keep?.Invoke(Value.Get(context));
}
