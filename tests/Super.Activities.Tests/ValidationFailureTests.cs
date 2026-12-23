using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Serialization;
using UiPath.Core;
using Xunit;

namespace Super.Activities.Tests;

// XAML looks up types by assembly name in the whole process and would also find the copies in a host.
// Run these tests after all others, which compile workflows in parallel.
[CollectionDefinition("Validation host", DisableParallelization = true)]
public sealed class ValidationHostCollection { }

/// <summary>Checks the exception type with and without UiPath's library. A context of its own replaces that library.</summary>
[Collection("Validation host")]
public sealed class ValidationFailureTests
{
    [Fact]
    public void UiPathsBusinessExceptionReachesATypedCatch() => RaisesUiPathsType();

    [Fact]
    public void WithoutUiPathsTypeASuperExceptionExplainsTheConsequence()
    {
        using var host = new Host(library: null);
        host.Run(RaisesSuperType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetryAndPollNeverRepeatInvalidData(bool withoutUiPath)
    {
        using var host = new Host(library: null);
        if (withoutUiPath) host.Run(StopsAtTheFirstFailure);
        else StopsAtTheFirstFailure();
    }

#if SUPER_ACTIVITIES_UIPATH
    [Fact]
    public void TheInstalledLibraryProvidesTheException()
    {
        var library = Environment.GetEnvironmentVariable("SUPER_ACTIVITIES_UIPATH");
        using var host = new Host(library);
        host.Run(RaisesUiPathsType);
        host.Run(StopsAtTheFirstFailure);
        Assert.Equal(library, Assert.Single(host.Assemblies, assembly => assembly.GetName().Name == "UiPath.System.Activities").Location);
    }
#endif

    [Fact]
    public void ErrorsKeepEveryFieldInAPersistedWorkflow()
    {
        DataValidationError[] errors = [new("Amount", 2, "number", "The value must be a number."), new("OrderId", null, "missing", "The column is missing.")];
        using var stream = new MemoryStream();
        var serializer = new DataContractSerializer(typeof(DataValidationError[]));
        serializer.WriteObject(stream, errors);
        stream.Position = 0;
        Assert.Equal(errors, (DataValidationError[])serializer.ReadObject(stream)!);
    }

    private static void RaisesUiPathsType()
    {
        BusinessRuleException? caught = null;
        var failure = new DelegateInArgument<BusinessRuleException>();
        WorkflowInvoker.Invoke(new TryCatch
        {
            Try = InvalidAmount(),
            Catches =
            {
                new Catch<BusinessRuleException>
                {
                    Action = new ActivityAction<BusinessRuleException>
                    {
                        Argument = failure,
                        Handler = new Capture<BusinessRuleException> { Value = failure, Keep = error => caught = error }
                    }
                }
            }
        });
        Assert.Equal(["Validate Arguments found 1 problem.", "\"in_Amount\" [number] The value must be a number."], caught!.Message.Split(Environment.NewLine));
        Assert.Null(caught.InnerException);
    }

    private static void RaisesSuperType()
    {
        var error = Assert.Throws<DataValidationException>(() => WorkflowInvoker.Invoke(InvalidAmount()));
        Assert.Equal(
        [
            "Validate Arguments found 1 problem.", "\"in_Amount\" [number] The value must be a number.",
            "This project has no UiPath.Core.BusinessRuleException. REFramework treats this error as a system exception and can retry the item. " +
            "Install a compatible UiPath.System.Activities package to raise a business exception."
        ], error.Message.Split(Environment.NewLine));
        Assert.Equal([new("in_Amount", null, "number", "The value must be a number.")], error.Errors);
        Assert.Null(error.InnerException);
    }

    private static void StopsAtTheFirstFailure()
    {
        var runs = 0;
        ActivityAction Body() => new() { Handler = InvalidAmount(new Step(() => runs++)) };
        var retry = new RetryWithBackoff { Body = Body(), InitialDelay = TimeSpan.Zero, RetryOn = "System.Exception" };
        Assert.StartsWith("Validate Arguments found", Assert.ThrowsAny<Exception>(() => WorkflowInvoker.Invoke(retry, Job.Limit)).Message);
        Assert.Equal(1, runs);

        var poll = new PollUntil<int> { Body = Body(), Value = new Literal<int>(), Condition = new Literal<bool>(true), NotReadyOn = "System.Exception" };
        Assert.StartsWith("Validate Arguments found", Assert.ThrowsAny<Exception>(() => WorkflowInvoker.Invoke(poll, Job.Limit)).Message);
        Assert.Equal(2, runs);

        // Turning the filter off repeats both types.
        retry = new RetryWithBackoff { Body = Body(), InitialDelay = TimeSpan.Zero, StopOnBusinessException = false };
        Assert.ThrowsAny<Exception>(() => WorkflowInvoker.Invoke(retry, Job.Limit));
        Assert.Equal(5, runs);
    }

    private static Sequence InvalidAmount(params Activity[] first)
    {
        var sequence = new Sequence { Variables = { new Variable<string>("in_Amount", "private") } };
        foreach (var activity in first) sequence.Activities.Add(activity);
        sequence.Activities.Add(new ValidateArguments { Rules = new() { ["in_Amount"] = "number" } });
        return sequence;
    }

    /// <summary>Runs a test method with its own copy of the package and the given UiPath library, or without one.</summary>
    private sealed class Host(string? library) : AssemblyLoadContext("validation-host", isCollectible: true), IDisposable
    {
        protected override Assembly? Load(AssemblyName name) => name.Name switch
        {
            "UiPath.System.Activities" => library == null ? throw new FileNotFoundException() : LoadFromAssemblyPath(library),
            "Super.Activities" or "Super.Activities.Tests" => LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll")),
            _ => null
        };

        internal void Run(Action test)
        {
            var type = LoadFromAssemblyName(typeof(ValidationFailureTests).Assembly.GetName()).GetType(typeof(ValidationFailureTests).FullName!)!;
            type.GetMethod(test.Method.Name, BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Action>()();
        }

        public void Dispose() => Unload();
    }
}
