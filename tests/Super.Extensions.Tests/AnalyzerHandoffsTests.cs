using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.SuperInitializeAnalyzerTests.AnalyzerProxy;

namespace Super.Extensions.Tests;

public sealed class AnalyzerHandoffsTests
{
    private const string Invoke = "UiPath.Core.Activities.InvokeWorkflowFile, UiPath.System.Activities, Version=26.10.2.0";
    private const string Queue = "UiPath.Core.Activities.AddQueueItem";
    private const string Job = "UiPath.Core.Activities.StartJob";
    private const string Initialize = "Super.Extensions.SuperInitialize, Super.Extensions";
    private const string WriteLine = "System.Activities.Statements.WriteLine";

    [Theory]
    [InlineData("Workflow file name", "\"Children\\Pay.xaml\"", true)]
    [InlineData("WorkflowFileName", "Children/Pay.xaml", true)]
    [InlineData("WorkflowFileName", "\"./Children/Returns/../Pay.xaml\"", null)]
    [InlineData("Workflow file name", "\"C:\\Project\\CHILDREN\\pay.xaml\"", true)]
    public void IsolatedTargetsAreRelativeToTheProjectAndUseTheEntryPlacementRule(
        string member, string path, bool? literal)
    {
        var caller = Workflow("Jobs/Parent.xaml", Sequence(Activity(Initialize),
            Isolated(path, literal, member), Isolated(path, literal, member)));
        var other = Workflow("Jobs/Children/Pay.xaml", Activity(WriteLine));
        bool Uncovered(params IActivityModel[] steps) => AnalyzerHandoffs.HasUncoveredTarget(
            Project(caller, other, Workflow("Children/Pay.xaml", Sequence(steps))));

        Assert.False(Uncovered(Activity(Initialize), Activity(WriteLine)));
        Assert.True(Uncovered(Activity(WriteLine), Activity(Initialize)));
        Assert.True(Uncovered(Activity("Another.SuperInitialize")));
        Assert.True(Uncovered());
    }

    [Theory]
    [InlineData("path", false)]
    [InlineData("\"Child.xaml\"", false)]
    [InlineData("\"Child\" & \".xaml\"", null)]
    [InlineData("\"../Child.xaml\"", true)]
    [InlineData("\"C:\\Other\\Child.xaml\"", true)]
    [InlineData("\"Missing.xaml\"", true)]
    [InlineData("\"Child.cs\"", true)]
    [InlineData(null, false)]
    public void UnknownTargetsCannotProveCoverage(string? path, bool? literal)
    {
        var project = Project(Workflow("Main.xaml", Isolated(path, literal)), Workflow("Child.xaml", Activity(Initialize)));
        Assert.True(AnalyzerHandoffs.HasUncoveredTarget(project));
    }

    [Fact]
    public void MissingOrAmbiguousFileArgumentsNeedReview()
    {
        var argument = Member<IArgumentModel>("Workflow file name", "\"Child.xaml\"", true);
        bool NeedsReview(params IArgumentModel[] arguments)
        {
            var call = Activity(Invoke, arguments: arguments, properties: [Member<IPropertyModel>("Isolated", "True")]);
            return AnalyzerHandoffs.HasUncoveredTarget(Project(Workflow("Main.xaml", call),
                Workflow("Child.xaml", Activity(Initialize))));
        }
        Assert.True(NeedsReview());
        Assert.True(NeedsReview(argument, argument));
        Assert.False(NeedsReview(argument));
    }

    [Fact]
    public void RejectsAbsentAmbiguousOrPartiallyCoveredTargets()
    {
        var caller = Workflow("Main.xaml", Sequence(Isolated("\"A.xaml\""), Isolated("\"B.xaml\"")));
        var a = Workflow("A.xaml", Activity(Initialize));
        var b = Workflow("B.xaml", Activity(Initialize));
        Assert.False(AnalyzerHandoffs.HasUncoveredTarget(Project(a, caller, b)));
        Assert.True(AnalyzerHandoffs.HasUncoveredTarget(Project(a, caller)));
        Assert.True(AnalyzerHandoffs.HasUncoveredTarget(Project(a, caller, Workflow("B.xaml", null))));
        Assert.True(AnalyzerHandoffs.HasUncoveredTarget(Project(caller, a, b, Workflow("./b.xaml", Activity(Initialize)))));
    }

    [Fact]
    public void DisabledAndNonIsolatedCallsNeedNoSeparateCoverage()
    {
        var isolated = Isolated("\"Missing.xaml\"");
        var caller = Workflow("Main.xaml", Sequence(
            Activity("UiPath.Core.Activities.CommentOut", [isolated, Activity(Job)]),
            Activity(Invoke), Activity(Invoke, properties: [Member<IPropertyModel>("Isolated", "False")]),
            Activity("Other.InvokeWorkflowFile", properties: [Member<IPropertyModel>("Isolated", "True")])));
        Assert.False(AnalyzerHandoffs.HasUncoveredTarget(Project(caller)));
        Assert.False(AnalyzerHandoffs.HasUncoveredTarget(Project()));
        Assert.False(AnalyzerHandoffs.MissingTrace(isolated));
    }

    [Theory]
    [InlineData(Job)]
    [InlineData("UiPath.Core.Activities.BeginProcess")]
    [InlineData("UiPath.Core.Activities.InvokeProcess, UiPath.System.Activities, Version=26.10.2.0")]
    [InlineData("UiPath.Activities.System.Jobs.RunJob")]
    [InlineData("UiPath.Persistence.Activities.Job.StartJobAndGetReference")]
    public void ALocalEntryPointWithTheSameNameCannotEstablishExternalProcessCoverage(string type)
    {
        var launch = Activity(type, arguments: [Member<IArgumentModel>("Entry point", "\"Child.xaml\"", true)]);
        var project = Project(Workflow("Main.xaml", Sequence(Activity(Initialize), launch)),
            Workflow("Child.xaml", Activity(Initialize)));
        Assert.True(AnalyzerHandoffs.HasUncoveredTarget(project));
        Assert.True(AnalyzerHandoffs.MissingTrace(launch));
    }

    [Theory]
    [InlineData(Queue)]
    [InlineData("UiPath.Core.Activities.AddTransactionItem")]
    [InlineData("UiPath.Core.Activities.BulkAddQueueItems")]
    [InlineData("UiPath.Persistence.Activities.Queue.AddQueueItemAndGetReference")]
    public void QueueWritersOnlyNeedTheTraceReview(string type)
    {
        var writer = Activity(type);
        Assert.False(AnalyzerHandoffs.HasUncoveredTarget(Project(Workflow("Main.xaml", writer))));
        Assert.True(AnalyzerHandoffs.MissingTrace(writer));
    }

    [Theory]
    [InlineData("UiPath.Core.Activities.GetQueueItems")]
    [InlineData("UiPath.Core.Activities.GetTransactionItem")]
    [InlineData("UiPath.Core.Activities.StopJob")]
    [InlineData("UiPath.Core.Activities.StartJobLater")]
    [InlineData("Other.AddQueueItem")]
    public void IgnoresReadersAndLookalikes(string type)
    {
        var activity = Activity(type);
        Assert.False(AnalyzerHandoffs.HasUncoveredTarget(Project(Workflow("Main.xaml", activity))));
        Assert.False(AnalyzerHandoffs.MissingTrace(activity));
    }

    [Theory]
    [InlineData(Queue, "traceparent", "\"Some trace\"", false)]
    [InlineData("UiPath.Core.Activities.InvokeProcess", "in_TraceParent", "\"Some trace\"", false)]
    [InlineData(Queue, "traceparent", "parent", false)]
    [InlineData(Job, "in_TraceParent", "parent", false)]
    [InlineData(Job, "TRACEPARENT", "parent", false)]
    [InlineData(Job, "traceparent", "\"\"", true)]
    [InlineData(Queue, "traceparent", "\" \"", true)]
    [InlineData(Job, "traceparent", "Nothing", true)]
    [InlineData(Queue, "traceparent", "null", true)]
    [InlineData(Queue, "traceparent", null, true)]
    [InlineData(Queue, "tracestate", "state", true)]
    [InlineData(Job, "CorrelationId", "id", true)]
    [InlineData(Queue, "Reference", "\"traceparent\"", true)]
    [InlineData(Job, "Arguments variable", "traceparent", true)]
    [InlineData(Job, "NotTraceparent", "parent", true)]
    public void ChecksTheHandoffMemberNameAndBinding(string type, string name, string? expression, bool missing)
    {
        var handoff = Activity(type, arguments: [Member<IArgumentModel>(name, expression)]);
        Assert.Equal(missing, AnalyzerHandoffs.MissingTrace(handoff));
    }

    [Fact]
    public void OnlyOutgoingDataProvidesEvidenceOfTracePropagation()
    {
        var result = Member<IArgumentModel>("traceparent", "response", direction: ArgumentDirection.Out);
        var property = Member<IPropertyModel>("traceparent", "parent");
        var unrelated = For<IArgumentModel>((name, _) => name == "get_DisplayName" ? "Password" :
            throw new InvalidOperationException("The analyzer must not read unrelated values."));
        Assert.True(AnalyzerHandoffs.MissingTrace(Activity(Job, arguments: [unrelated, result], properties: [property])));
        var both = Member<IArgumentModel>("traceparent", "parent", direction: ArgumentDirection.InOut);
        Assert.False(AnalyzerHandoffs.MissingTrace(Activity(Job, arguments: [unrelated, both])));
    }

    [Theory]
    [InlineData("itemInformation", "itemInformation", false)]
    [InlineData(" itemInformation ", "itemInformation", false)]
    [InlineData("headers", "itemInformation", true)]
    [InlineData("Nothing", "Nothing", true)]
    [InlineData(null, null, true)]
    public void InjectTraceContextOnTheSameDictionaryIsEvidence(string? target, string? dictionary, bool missing)
    {
        var inject = Activity(typeof(InjectTraceContext).FullName!, arguments: [Member<IArgumentModel>("Target", target)]);
        var add = Activity(Queue, arguments: [Member<IArgumentModel>("Item collection", dictionary)]);
        Assert.Equal(missing, AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(inject, add))));
        // One covered handoff says nothing about another, and a disabled step adds nothing.
        Assert.True(AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(inject, add, Activity(Job)))));
        Assert.True(AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml",
            Sequence(Activity("UiPath.Core.Activities.CommentOut", [inject]), add))));
    }

    [Theory]
    [InlineData(Queue, "Item Collection", false)]
    [InlineData(Queue, "ItemInformationCollection", false)]
    [InlineData("UiPath.Persistence.Activities.Queue.AddQueueItemAndGetReference", "Item information collection", false)]
    [InlineData("UiPath.Core.Activities.InvokeProcess", "Arguments variable", false)]
    [InlineData("UiPath.Core.Activities.StartJob", "Arguments Variable", false)]
    [InlineData("UiPath.Activities.System.Jobs.RunJob", "Input", false)]
    // The started process gets the context inside its business data, where nothing looks for it.
    [InlineData("UiPath.Core.Activities.StartJob", "in_Payload", true)]
    [InlineData("UiPath.Core.Activities.StartJob", "Input", true)]
    [InlineData(Queue, "Customer", true)]
    public void OnlyTheInputForTheWholeDictionaryPassesTheContextOn(string type, string name, bool missing)
    {
        var inject = Inject("data", type.Contains(".Queue") || type == Queue ? "Message" : "JobArguments");
        var handoff = Activity(type, arguments: [Member<IArgumentModel>(name, "data")]);
        Assert.Equal(missing, AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(inject, handoff))));
    }

    [Theory]
    [InlineData(null, true, false)]
    [InlineData("", true, false)]
    [InlineData("Message", true, false)]
    [InlineData("JobArguments", false, true)]
    [InlineData("\"Job arguments\"", false, true)]
    [InlineData("TraceContextKeys.JobArguments", false, true)]
    // A later value or a binding that nobody can read here proves nothing against the step.
    [InlineData("7", true, true)]
    [InlineData("[keys]", true, true)]
    public void TheNamesMustFitTheReceiver(string? keys, bool fitsQueue, bool fitsJob)
    {
        var queue = Activity(Queue, arguments: [Member<IArgumentModel>("Item collection", "data")]);
        var job = Activity("UiPath.Activities.System.Jobs.RunJob", arguments: [Member<IArgumentModel>("Input", "data")]);
        Assert.Equal(!fitsQueue, AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(Inject("data", keys), queue))));
        Assert.Equal(!fitsJob, AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(Inject("data", keys), job))));
        // Each receiver can have its own step.
        Assert.False(AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml",
            Sequence(Inject("data", "Message"), Inject("data", "JobArguments"), queue, job))));
    }

    [Fact]
    public void AnOutputOrAnotherPropertyWithTheSameVariableIsNoEvidence()
    {
        var type = typeof(InjectTraceContext).FullName!;
        var add = Activity(Queue, arguments: [Member<IArgumentModel>("Item collection", "item")]);
        var result = Activity(type, arguments: [Member<IArgumentModel>("Injected", "item", direction: ArgumentDirection.Out)]);
        Assert.True(AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(result, add))));
        var inject = Activity(type, arguments: [Member<IArgumentModel>("Target", "item")]);
        var output = Activity(Queue, arguments: [Member<IArgumentModel>("Result", "item", direction: ArgumentDirection.Out)]);
        Assert.True(AnalyzerHandoffs.MissingTrace(Workflow("Main.xaml", Sequence(inject, output))));
    }

    private static IProjectModel Project(params IWorkflowModel[] workflows) => For<IProjectModel>((name, _) => name switch
    {
        "get_Workflows" => workflows,
        "get_Directory" => @"C:\Project",
        _ => throw new NotSupportedException(name)
    });

    private static IWorkflowModel Workflow(string path, IActivityModel? root) => For<IWorkflowModel>((name, _) => name switch
    {
        "get_RelativePath" => path,
        "get_Root" => root,
        _ => throw new NotSupportedException(name)
    });

    private static IActivityModel Sequence(params IActivityModel[] steps) =>
        Activity("System.Activities.Statements.Sequence", steps);

    private static IActivityModel Inject(string target, string? keys) => Activity(typeof(InjectTraceContext).FullName!,
        arguments: [Member<IArgumentModel>("Target", target)],
        properties: keys == null ? [] : [Member<IPropertyModel>("Keys", keys)]);

    private static IActivityModel Isolated(string? path, bool? literal = true, string member = "Workflow file name") =>
        Activity(Invoke, arguments: [Member<IArgumentModel>(member, path, literal)],
            properties: [Member<IPropertyModel>("Isolated", "True")]);

    private static IActivityModel Activity(string type, IActivityModel[]? children = null,
        IArgumentModel[]? arguments = null, IPropertyModel[]? properties = null) =>
        For<IActivityModel>((name, _) => name switch
        {
            "get_Type" => type,
            "get_Children" => children ?? [],
            "get_Arguments" => arguments ?? [],
            "get_Properties" => properties ?? [],
            "get_InternalArguments" => Array.Empty<IArgumentModel>(),
            "get_InternalProperties" => Array.Empty<IPropertyModel>(),
            _ => throw new NotSupportedException(name)
        });

    private static T Member<T>(string displayName, string? value, bool? literal = null,
        ArgumentDirection direction = ArgumentDirection.In) where T : class, IMemberModel =>
        For<T>((name, _) => name switch
        {
            "get_DisplayName" => displayName,
            "get_DefinedExpression" => value,
            "get_Direction" => direction,
            "get_HasLiteralExpression" => literal,
            _ => throw new NotSupportedException(name)
        });
}
