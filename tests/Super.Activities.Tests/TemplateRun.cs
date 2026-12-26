using System.Activities;
using System.Activities.Expressions;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Activities.Tests;

/// <summary>Runs the template steps as a workflow would.</summary>
internal static class TemplateRun
{
    internal static string Render(string template, object? data, Action<RenderTemplate>? configure = null)
    {
        var step = new RenderTemplate { Template = Known(template), Data = new InArgument<object>(_ => data!) };
        configure?.Invoke(step);
        return (string)WorkflowInvoker.Invoke(step, Job.Limit)["Result"];
    }

    internal static string RenderFile(string project, string file, object? data, Action<RenderTemplateFile>? configure = null)
    {
        var step = new RenderTemplateFile { TemplateFile = Known(file), Data = new InArgument<object>(_ => data!) };
        configure?.Invoke(step);
        return (string)In(project, step)["Result"];
    }

    internal static TemplateError[] Problems(string template) => Problems(new ValidateTemplate { Template = Known(template) }, null);
    internal static TemplateError[] ProblemsOf(string project, string file) => Problems(new ValidateTemplate { TemplateFile = Known(file) }, project);

    private static TemplateError[] Problems(ValidateTemplate step, string? project)
    {
        var outputs = project == null ? WorkflowInvoker.Invoke(step, Job.Limit) : In(project, step);
        var errors = (TemplateError[])outputs["Errors"];
        Assert.Equal(errors.Length == 0, outputs["IsValid"]);
        return errors;
    }

    /// <summary>The only problem of a step that fails, without the heading.</summary>
    internal static string Failure(Action run)
    {
        var error = Assert.Throws<TemplateException>(run);
        Assert.EndsWith("found 1 problem in the template." + Environment.NewLine + Assert.Single(error.Errors), error.Message);
        return error.Errors[0].ToString();
    }

    // A literal is checked when the workflow is loaded. Take the text from an expression, so that a mistake appears in the run.
    private static InArgument<string> Known(string text) => new(new LambdaValue<string>(_ => text));

    private static IDictionary<string, object> In(string project, Activity step)
    {
        var invoker = new WorkflowInvoker(step);
        invoker.Extensions.Add((IExecutorRuntime)(object)RobotJob.In(project));
        return invoker.Invoke(Job.Limit);
    }
}

/// <summary>A Robot that only knows the project folder of its job.</summary>
public class RobotJob : DispatchProxy
{
    private string _project = "";

    internal static RobotJob In(string project) => Create<IExecutorRuntime>(project);

    private static RobotJob Create<T>(string project)
    {
        var proxy = (RobotJob)(object)DispatchProxy.Create<T, RobotJob>()!;
        proxy._project = project;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IExecutorRuntime.HasFeature) => args is [ExecutorFeatureKeys.RunningJobInformationV7],
        "get_" + nameof(IExecutorRuntime.RunningJobInformation) => Create<IRunningJobInformation>(_project),
        "get_" + nameof(IRunningJobInformation.ProjectDirectory) => _project,
        _ => null
    };
}
