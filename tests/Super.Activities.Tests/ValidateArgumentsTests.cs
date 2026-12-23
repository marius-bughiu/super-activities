using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using UiPath.Core;
using Xunit;

namespace Super.Activities.Tests;

public sealed class ValidateArgumentsTests
{
    [Fact]
    public void EveryProblemIsListedInOneBusinessException()
    {
        var run = ValidationRun.Of(Check(("in_OrderId", "required; regex [A-Z]{2}[0-9]{4}"), ("in_Amount", "number 0.01..1000"), ("in_Email", "email"), ("in_Iban", "required")),
            new Variable<string>("in_OrderId", "private-order"), new Variable<decimal>("in_Amount", 0m), new Variable<string>("in_Email", "name@example.com"), new Variable<string>("in_Iban"));

        Assert.Equal(string.Join(Environment.NewLine,
            "Validate Arguments found 3 problems.",
            "\"in_OrderId\" [regex] The text does not match the required pattern.",
            "\"in_Amount\" [number] The value must be from 0.01 to 1000.",
            "\"in_Iban\" [required] The value is missing."), Assert.IsType<BusinessRuleException>(run.Failure).Message);
        Assert.False(run.IsValid);
        Assert.Equal([
            new("in_OrderId", null, "regex", "The text does not match the required pattern."),
            new("in_Amount", null, "number", "The value must be from 0.01 to 1000."),
            new("in_Iban", null, "required", "The value is missing.")], run.Errors);
    }

    [Fact]
    public void ValidValuesContinueTheWorkflow()
    {
        var run = ValidationRun.Of(Check(("in_Amount", "required; number 0.."), ("in_Note", "optional")),
            new Variable<double>("in_Amount", 1.5), new Variable<string>("in_Note"));
        Assert.Null(run.Failure);
        Assert.True(run.IsValid);
        Assert.Empty(run.Errors);
    }

    [Fact]
    public void WithoutTheExceptionTheOutputsReportTheProblems()
    {
        var step = Check(("in_Amount", "number"));
        step.ThrowOnInvalid = false;
        var run = ValidationRun.Of(step, new Variable<string>("in_Amount", "x"));
        Assert.Null(run.Failure);
        Assert.False(run.IsValid);
        Assert.Equal(["in_Amount number"], run.Failed);
    }

    [Fact]
    public void RejectedValuesAreWrittenOnlyOnRequest()
    {
        var step = Check(("in_Amount", "number"), ("in_Iban", "iban"), ("in_Name", "required"));
        Variable[] variables = [new Variable<string>("in_Amount", "12,5\r\nforged line"), new Variable<string>("in_Iban", new string('x', 300)), new Variable<string>("in_Name", " ")];
        Assert.DoesNotContain("forged", ValidationRun.Of(step, variables).Failure!.ToString());

        step = Check(("in_Amount", "number"), ("in_Iban", "iban"), ("in_Name", "required"));
        step.IncludeRejectedValues = true;
        variables = [new Variable<string>("in_Amount", "12,5\r\nforged line"), new Variable<string>("in_Iban", new string('x', 300)), new Variable<string>("in_Name", " ")];
        Assert.Equal([
            "The value must be a number. Value: \"12,5  forged line\".",
            $"The value must be an IBAN that starts with a registered country code. Value: \"{new string('x', 200)}\"...[truncated, 300 chars].",
            "The value is missing."], ValidationRun.Of(step, variables).Errors.Select(error => error.Message));
    }

    [Fact]
    public void ValuesFollowTheChosenCulture()
    {
        var step = Check(("in_Amount", "number 1.5"));
        step.Culture = "de-DE";
        Assert.Null(ValidationRun.Of(step, new Variable<string>("in_Amount", "1,5")).Failure);
    }

    [Fact]
    public void ARuleCanBeAnExpression()
    {
        var limit = new Variable<int>("limit", 5);
        var step = Check(("in_Count", "optional"));
        step.Rules["in_Count"] = new(context => "integer ..".Insert(10, limit.Get(context).ToString()));
        Assert.Equal("The value must be at most 5.", Assert.Single(ValidationRun.Of(step, limit, new Variable<int>("in_Count", 6)).Errors).Message);
    }

    // Names resolve like in an expression at the same place.
    [Fact]
    public void NamesMatchTheInnermostArgumentOrVariableInScope()
    {
        var item = new DelegateInArgument<string>("item");
        var errors = new Variable<DataValidationError[]>();
        DataValidationError[] found = [];
        var step = Check(("in_Outer", "regex -"), ("in_Shadowed", "regex -"), ("ITEM", "regex -"), ("Culture", "regex -"), ("Total", "regex -"));
        (step.IncludeRejectedValues, step.ThrowOnInvalid, step.Errors) = (true, false, errors);
        var process = new DynamicActivity
        {
            Properties =
            {
                new DynamicActivityProperty { Name = "in_Outer", Type = typeof(InArgument<string>) },
                new DynamicActivityProperty { Name = "in_Shadowed", Type = typeof(InArgument<string>) },
                new DynamicActivityProperty { Name = "Culture", Type = typeof(InArgument<string>) }
            },
            Implementation = () => new Sequence
            {
                Variables = { errors, new Variable<string>("in_Shadowed", "variable"), new Variable<string>("total", "other case"), new Variable<string>("Total", "exact case") },
                Activities =
                {
                    new ForEach<string>
                    {
                        Values = new InArgument<IEnumerable<string>>(_ => new[] { "first" }),
                        Body = new ActivityAction<string>
                        {
                            Argument = item,
                            Handler = new Sequence { Activities = { step, new Capture<DataValidationError[]> { Value = errors, Keep = value => found = value } } }
                        }
                    }
                }
            }
        };
        WorkflowInvoker.Invoke(process, new Dictionary<string, object> { ["in_Outer"] = "argument", ["in_Shadowed"] = "hidden", ["Culture"] = "workflow argument" });
        Assert.Equal(["\"argument\".", "\"variable\".", "\"first\".", "\"workflow argument\".", "\"exact case\"."],
            found.Select(error => error.Message.Split("Value: ")[1]));
    }

    [Fact]
    public void AnInvokedWorkflowCannotCheckTheVariablesOfItsCaller()
    {
        var step = Check(("caller", "required"));
        var child = new DynamicActivity { Implementation = () => step };
        var workflow = new Sequence { Variables = { new Variable<string>("caller", "x") }, Activities = { child } };
        Assert.Contains("\"caller\": no argument or variable in scope has this name.",
            Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(workflow)).Message);
    }

    // A defect in the workflow is not a business exception. REFramework must not hide it as a bad transaction.
    [Fact]
    public void EveryMistakeInTheSettingsIsReportedBeforeAnyValueIsRead()
    {
        var step = Check(("in_Amount", ""), ("Culture", "required"), ("in_Name", "optional"));
        step.Rules["in_Amount"] = new(_ => "number 5..1; requird");
        step.Culture = "de-XX";
        var run = ValidationRun.Of(step, new Variable<string>("in_Amount", "private"));
        Assert.Equal(string.Join(Environment.NewLine,
            "Validate Arguments has invalid settings.",
            "\"in_Amount\": number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.",
            "\"in_Amount\": \"requird\" is not a rule. Separate rules with semicolons and use required, optional, text, integer, number, date, boolean, length, email, luhn, iban, unique, regex.",
            "\"Culture\": no argument or variable in scope has this name.",
            "\"in_Name\": no argument or variable in scope has this name.",
            "Culture: \"de-XX\" is not a known name. Use one such as de-DE."), Assert.IsType<ArgumentException>(run.Failure).Message);
        Assert.Empty(run.Errors ?? []);
    }

    [Fact]
    public void StudioShowsMistakesInConstantRules()
    {
        var step = Check(("in_Amount", "number 5..1"), ("in_Amuont", "required"), ("in_Later", "required"), ("in_Empty", "required"), ("in_Null", "required"));
        step.Rules["in_Later"] = new(_ => "requird");
        step.Rules["in_Empty"] = new();
        step.Rules["in_Null"] = null!;
        var result = ActivityValidationServices.Validate(new Sequence
        {
            Variables = { new Variable<int>("in_Amount"), new Variable<int>("in_Later"), new Variable<int>("in_Empty"), new Variable<int>("in_Null") },
            Activities = { step }
        });
        Assert.Equal([
            "\"in_Amount\": number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.",
            "\"in_Empty\": rules are missing. Use optional to accept every value.",
            "\"in_Null\": rules are missing. Use optional to accept every value."], result.Errors.Select(error => error.Message));
        Assert.All(result.Errors, error => Assert.Equal((step, "Rules"), (error.Source, error.PropertyName)));
        Assert.Equal("\"in_Amuont\": no argument or variable in scope has this name.", Assert.Single(result.Warnings).Message);

        result = ActivityValidationServices.Validate(new ValidateArguments { Rules = null });
        Assert.Equal("Rules needs at least one row.", Assert.Single(result.Errors).Message);
    }

    // Studio can store a cleared field as null or without an expression.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearedFieldsKeepTheirDefaults(bool empty)
    {
        var step = Check(("in_Amount", "number"));
        step.Culture = empty ? new() : null!;
        step.IncludeRejectedValues = empty ? new() : null!;
        step.ThrowOnInvalid = empty ? new() : null!;
        Assert.IsType<BusinessRuleException>(ValidationRun.Of(step, new Variable<string>("in_Amount", "private")).Failure);

        step = Check(("in_Amount", "number"));
        step.IsValid = empty ? new() : null!;
        step.Errors = empty ? new() : null!;
        var error = Assert.Throws<BusinessRuleException>(() => WorkflowInvoker.Invoke(
            new Sequence { Variables = { new Variable<string>("in_Amount", "private") }, Activities = { step } }));
        Assert.DoesNotContain("private", error.Message);
    }

    private static ValidateArguments Check(params (string Name, string Rules)[] rows)
    {
        var step = new ValidateArguments();
        foreach (var (name, rules) in rows) step.Rules.Add(name, rules);
        return step;
    }
}
