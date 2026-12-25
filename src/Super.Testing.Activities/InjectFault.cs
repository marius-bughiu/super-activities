using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Testing.Activities;

/// <summary>
/// Throws a chosen exception the first times it runs, so that a test reaches the Catch and retry paths. Does nothing
/// unless Project Settings turn on the test profile. Belongs in a Super Scope, before the step that should fail.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Throws an exception inside a Super Scope in test runs. Does nothing while the Test profile setting is off, which is the default.")]
public sealed class InjectFault : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Inject Fault";
    internal const string ExceptionTypeDescription = "Full name of the exception type, such as System.TimeoutException or UiPath.Core.BusinessRuleException. System.TimeoutException if empty.";
    internal const string MessageDescription = "Message of the exception. The Robot can log it, so use test data only.";
    internal const string TimesDescription = "How many executions of this step throw in one workflow run. Later executions do nothing. 1 by default.";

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

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
        metadata.AddDefaultExtensionProvider(static () => new Counter());
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var settings = (RunConfiguration)SuperExtensions.SettingsForRun(context);
        if (!settings.TestProfile) return;
        // The scope marks the steps that a test can break, and its interceptors see the fault like a real one.
        if (SuperExtensions.ScopeForRun(context) == null)
            throw new InvalidOperationException("Put Inject Fault into a Super Scope, together with the step that should fail.");
        int times = Times.Get(context);
        if (times < 0) throw new ArgumentOutOfRangeException(nameof(Times), "Use zero or more.");
        int run = context.GetExtension<Counter>().Next(Id);
        if (run > times) return;

        string? type = ExceptionType.Get(context);
        var fault = FaultFactory.Create(string.IsNullOrWhiteSpace(type) ? typeof(TimeoutException).FullName : type,
            Message.Get(context) ?? "Raised by Inject Fault.");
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
