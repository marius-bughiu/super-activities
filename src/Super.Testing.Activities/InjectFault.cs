using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Testing.Activities;

/// <summary>
/// Throws a chosen exception the first times it runs, so that a test reaches the Catch and retry paths. Does nothing
/// unless Project Settings turn on the test profile, and does not evaluate its inputs then. Belongs in a Super Scope, before the step that should fail.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Throws an exception inside a Super Scope in test runs. Does nothing while the Test profile setting is off, which is the default.")]
public sealed class InjectFault : NativeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Inject Fault";
    internal const string ExceptionTypeDescription = "Full name of the exception type, such as System.TimeoutException or UiPath.Core.BusinessRuleException. System.TimeoutException if empty.";
    internal const string MessageDescription = "Message of the exception. The Robot can log it, so use test data only.";
    internal const string TimesDescription = "How many executions of this step throw in one workflow run. Later executions do nothing. 1 by default.";

    private readonly Variable<string?> _type = new(), _message = new();

    /// <summary>Creates the activity with its registered name.</summary>
    public InjectFault() => DisplayName = DefaultDisplayName;

    /// <summary>Full name of a public exception type. Defaults to <see cref="TimeoutException"/>.</summary>
    [Description(ExceptionTypeDescription)]
    public InArgument<string> ExceptionType { get; set; } = new();

    /// <summary>Message of the exception.</summary>
    [Description(MessageDescription)]
    public InArgument<string> Message { get; set; } = new();

    /// <summary>Number of executions that throw. Defaults to 1.</summary>
    [Description(TimesDescription)]
    public InArgument<int> Times { get; set; } = 1;

    // The runtime evaluates a declared argument before Execute. While the test profile is off, not even the expression
    // of an input may run, so the expressions are children here, like the condition of a While.
    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        foreach (var input in new Argument?[] { ExceptionType, Message, Times })
            if (input?.Expression is { } expression) metadata.AddChild(expression);
        metadata.AddImplementationVariable(_type);
        metadata.AddImplementationVariable(_message);
        SuperExtensions.RegisterConfiguration(metadata);
        metadata.AddDefaultExtensionProvider(static () => new Counter());
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var settings = (RunConfiguration)SuperExtensions.SettingsForRun(context);
        if (!settings.TestProfile) return;
        // The scope marks the steps that a test can break, and its interceptors see the fault like a real one.
        if (SuperExtensions.ScopeForRun(context) == null)
            throw new InvalidOperationException("Put Inject Fault into a Super Scope, together with the step that should fail.");
        Evaluate(context, ExceptionType, OnExceptionType);
    }

    private void OnExceptionType(NativeActivityContext context, ActivityInstance? child, string? value)
    {
        _type.Set(context, value);
        Evaluate(context, Message, OnMessage);
    }

    private void OnMessage(NativeActivityContext context, ActivityInstance? child, string? value)
    {
        _message.Set(context, value);
        Evaluate(context, Times, Throw);
    }

    private static void Evaluate<T>(NativeActivityContext context, InArgument<T>? input, CompletionCallback<T> next)
    {
        if (Stopped(context)) return;
        if (input?.Expression is { } expression) context.ScheduleActivity(expression, next);
        else next(context, null!, default!);
    }

    // The cancellation can come between two inputs. An error would then end the whole workflow.
    private static bool Stopped(NativeActivityContext context)
    {
        if (!context.IsCancellationRequested) return false;
        context.MarkCanceled();
        return true;
    }

    private void Throw(NativeActivityContext context, ActivityInstance? child, int times)
    {
        if (Stopped(context)) return;
        if (times < 0) throw new ArgumentOutOfRangeException(nameof(Times), "Use zero or more.");
        int run = context.GetExtension<Counter>().Next(Id);
        if (run > times) return;

        string? type = _type.Get(context);
        var fault = FaultFactory.Create(string.IsNullOrWhiteSpace(type) ? typeof(TimeoutException).FullName : type,
            _message.Get(context) ?? "Raised by Inject Fault.");
        SuperExtensions.LogEachDiagnostic(context, "SUPER-D025",
            $"Inject Fault throws {fault.GetType().FullName}, {run} of {times}, because the test profile is on.");
        throw fault;
    }

    /// <summary>Counts the executions of each Inject Fault step in one workflow instance, across loops and retries.</summary>
    private sealed class Counter
    {
        private readonly Dictionary<string, int> _runs = new(StringComparer.Ordinal);
        internal int Next(string step) => _runs[step] = _runs.GetValueOrDefault(step) + 1;
    }
}
