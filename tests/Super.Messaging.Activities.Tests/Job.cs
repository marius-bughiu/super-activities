using System.Activities;

namespace Super.Messaging.Activities.Tests;

/// <summary>One workflow run with its first idle point and final outcome.</summary>
internal sealed class Job
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<ActivityInstanceState> _state = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Job(Activity root)
    {
        App = new WorkflowApplication(root)
        {
            Idle = _ => _idle.TrySetResult(),
            Completed = args =>
            {
                Error = args.TerminationException;
                Outputs = args.Outputs;
                _state.TrySetResult(args.CompletionState);
            },
            Aborted = args => _state.TrySetException(args.Reason)
        };
    }

    internal WorkflowApplication App { get; }
    internal Exception? Error { get; private set; }
    internal IDictionary<string, object>? Outputs { get; private set; }
    internal Task Idle => _idle.Task.WaitAsync(Limit);
    internal Task<ActivityInstanceState> Finished => _state.Task.WaitAsync(Limit);

    internal Job Start()
    {
        App.Run(Limit);
        return this;
    }
}

/// <summary>Runs a delegate on the workflow thread.</summary>
internal sealed class Step(Action run) : CodeActivity
{
    protected override void Execute(CodeActivityContext context) => run();
}

/// <summary>Hands a workflow value to the test.</summary>
internal sealed class Read<T>(InArgument<T> value, Action<T> use) : CodeActivity
{
    public InArgument<T> Value { get; set; } = value;
    protected override void Execute(CodeActivityContext context) => use(Value.Get(context));
}
