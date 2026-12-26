using System.Activities;
using System.Activities.Runtime.DurableInstancing;
using System.Activities.Statements;
using System.Security;
using Super.Shared;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>One workflow run on its own host, as one job of the Robot.</summary>
internal sealed class Job
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly TaskCompletionSource _persistable = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<WorkflowApplicationCompletedEventArgs> _completed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Job(Activity workflow, TestServer server, IExecutorRuntime? robot = null, InstanceStore? store = null,
        Dictionary<string, object>? inputs = null) : this(workflow, new TestServices(server), robot, store, inputs) { }

    internal Job(Activity workflow, CoordinationServices services, IExecutorRuntime? robot = null, InstanceStore? store = null,
        Dictionary<string, object>? inputs = null)
    {
        // A suspended instance cannot be loaded into a host that has inputs, not even empty ones.
        App = inputs is null ? new WorkflowApplication(workflow) : new WorkflowApplication(workflow, inputs);
        App.Completed = _completed.SetResult;
        App.Aborted = e => _completed.TrySetException(e.Reason);
        App.OnUnhandledException = _ => UnhandledExceptionAction.Terminate;
        App.Extensions.Add(() => services);
        if (robot is not null) App.Extensions.Add(robot);
        if (store is null) return;
        App.InstanceStore = store;
        App.PersistableIdle = _ =>
        {
            _persistable.TrySetResult();
            return PersistableIdleAction.None;
        };
    }

    internal WorkflowApplication App { get; }
    internal Task<WorkflowApplicationCompletedEventArgs> Completed => _completed.Task.WaitAsync(Limit);
    internal Task Persistable => _persistable.Task;

    internal Job Start()
    {
        App.Run(Limit);
        return this;
    }

    internal async Task<IDictionary<string, object>> Succeeds()
    {
        var end = await Completed;
        Assert.Null(end.TerminationException);
        Assert.Equal(ActivityInstanceState.Closed, end.CompletionState);
        return end.Outputs;
    }

    internal async Task<T> Fails<T>() where T : Exception
    {
        var end = await Completed;
        Assert.Equal(ActivityInstanceState.Faulted, end.CompletionState);
        return Assert.IsType<T>(end.TerminationException);
    }

    internal async Task IsCanceled() => Assert.Equal(ActivityInstanceState.Canceled, (await Completed).CompletionState);
}

/// <summary>Activities and settings that the scope tests share.</summary>
internal static class Make
{
    internal const string Connection = "server=synthetic;password=not-a-real-secret";

    internal static InArgument<SecureString> Connected => new(_ => Secret(Connection));

    internal static Dictionary<string, object> Values(string name, object value) => new() { [name] = value };

    internal static T Ready<T>(T activity, double wait = 0) where T : CoordinationActivity
    {
        activity.ConnectionString = Connected;
        activity.WaitTimeout = TimeSpan.FromSeconds(wait);
        return activity;
    }

    internal static RateLimitScope Limit(Activity body, int permits = 10, double wait = 300, string resource = "invoices/api") => new()
    {
        Resource = resource, Permits = permits, WaitTimeout = TimeSpan.FromSeconds(wait), ConnectionString = Connected, Body = Body(body)
    };

    internal static CircuitBreakerScope Circuit(Activity body, int threshold = 3, string resource = "invoices/api") => new()
    {
        Resource = resource, FailureThreshold = threshold, ConnectionString = Connected, Body = Body(body)
    };

    internal static LockScope Lock(Activity body, double wait = 0, string resource = "ledger") =>
        Ready(new LockScope { Resource = resource, Body = Body(body) }, wait);

    internal static ActivityAction Body(params Activity[] steps)
    {
        var body = new Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        return new ActivityAction { Handler = body };
    }

    /// <summary>A synchronous step. It blocks the workflow thread while it runs.</summary>
    internal static Activity Step(Action action) => new SyncStep(action);

    /// <summary>An asynchronous step that ends when its work does or when the scope cancels it.</summary>
    internal static Activity Async(Func<CancellationToken, Task> work) =>
        new AsyncStep { Work = new InArgument<Func<CancellationToken, Task>>(_ => work) };

    /// <summary>A step that ends only through cancellation.</summary>
    internal static Activity Forever(Action? started = null, Action? canceled = null) => Async(async cancellation =>
    {
        started?.Invoke();
        try { await Task.Delay(Timeout.Infinite, cancellation); }
        finally { canceled?.Invoke(); }
    });

    internal static SecureString Secret(string text)
    {
        var secret = new SecureString();
        foreach (var letter in text) secret.AppendChar(letter);
        secret.MakeReadOnly();
        return secret;
    }

    private sealed class SyncStep(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }
}
