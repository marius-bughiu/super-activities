using System.Activities;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Super.Extensions;

/// <summary>
/// Runs direct children in order after asking registered <see cref="ISuperScopeInterceptor"/>
/// instances for permission. An empty scope completes immediately. With no interceptors
/// installed the children run normally, without policy checks or timing.
/// </summary>
public sealed partial class SuperScope : NativeActivity
{
    private const int MaxAttempts = 3;
    private readonly Variable<int> _index = new();
    private readonly Variable<Attempt> _active = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly CompletionCallback _next;
    private readonly CompletionCallback _finish;
    private readonly FaultCallback _fault;

    /// <summary>Create an empty Super Scope.</summary>
    public SuperScope()
    {
        DisplayName = DefaultDisplayName;
        _next = Next;
        _finish = Finish;
        _fault = Fault;
    }

    /// <summary>Ordered children. Add another scope inside a container to check its own steps.</summary>
    [Description(ActivitiesDescription)]
    public Collection<Activity> Activities { get; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        if (Activities.Contains(null!)) metadata.AddValidationError("Super Scope requires non-null steps.");
        metadata.SetChildrenCollection(Activities);
        metadata.AddImplementationVariable(_index);
        metadata.AddImplementationVariable(_active);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddDefaultExtensionProvider(static () => new ScopeBinding());
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        if (Activities.Count == 0) return;
        var properties = context.Properties;
        var parent = properties.Find(SuperScopeInfo.Key) as SuperScopeInfo;
        properties.Add(SuperScopeInfo.Key, new SuperScopeInfo(context.ActivityInstanceId, parent));
        Schedule(context, Activities[0], 1);
    }

    private void Next(NativeActivityContext context, ActivityInstance child)
    {
        if (context.IsCancellationRequested || child.State != ActivityInstanceState.Closed) return;
        var next = _index.Get(context) + 1;
        if (next >= Activities.Count) return;
        _index.Set(context, next);
        Schedule(context, Activities[next], 1);
    }

    private void Schedule(NativeActivityContext context, Activity child, int number)
    {
        // Recheck for every direct child, including after an initializer or a reload.
        var dispatcher = context.GetExtension<ScopeBinding>()?.Fallback
            ?? context.GetExtension<ExtensionDispatchTrackingParticipant>();
        // This activity registers the provider itself. Without an attach there is no policy to ask.
        if (dispatcher?.Idle == true) dispatcher = null;
        var attempt = dispatcher == null ? null : Check(context, dispatcher, child, number);
        if (attempt == null)
        {
            context.ScheduleActivity(child, _next);
            return;
        }

        // Closures and a monotonic timestamp belong to this process. Allow persistence
        // again as soon as the last live callback has run and its child has stopped.
        _noPersist.Get(context).Enter(context);
        _active.Set(context, attempt);
        attempt.Start();
        context.ScheduleActivity(child, _finish, _fault);
    }

    private static Attempt? Check(NativeActivityContext context, ExtensionDispatchTrackingParticipant dispatcher,
        Activity child, int number)
    {
        Attempt? attempt = null;
        SuperScopeContext? input = null;
        var settings = dispatcher.Configuration;
        if (settings?.Disabled == true) return null;
        foreach (var extension in dispatcher.Extensions.Candidates)
        {
            if (extension.Extension is not ISuperScopeInterceptor policy) continue;
            if (settings is { Failed: false, HasExclusions: true } && settings.IsDisabled(policy.GetType())) continue;

            using var binding = new RuntimeScope(settings?.Runtime, settings);
            SuperScopeDecision? decision = null;
            if (dispatcher.Ready && !dispatcher.Failures.IsDisabled(policy))
            {
                try
                {
                    input ??= new(dispatcher.ContextFor(context.WorkflowInstanceId),
                        (SuperScopeInfo)context.Properties.Find(SuperScopeInfo.Key), child.Id, child.GetType(),
                        dispatcher.Policy.Redaction.Redact(child.DisplayName) ?? ValueRedaction.RedactedValue, number);
                    decision = policy.BeforeSchedule(input) ?? throw new InvalidOperationException();
                    dispatcher.Failures.RecordSuccess(policy, nameof(policy.BeforeSchedule));
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
                {
                    // Neither the exception nor its message may reach the workflow or logs.
                    dispatcher.Failures.RecordFailure(policy, nameof(policy.BeforeSchedule), DefaultDisplayName,
                        ex, includeMessage: false);
                }
            }

            // A tracking circuit breaker or a failed configuration must never silently
            // turn an installed policy's decision into permission to execute.
            if (decision == null || decision == SuperScopeDecision.Deny || !dispatcher.Ready)
            {
                attempt?.Complete(SuperScopeOutcome.Denied);
                throw new SuperPolicyViolationException(child.Id);
            }
            if (decision.After is { } after)
                (attempt ??= new(number, settings, dispatcher.Failures)).Add(policy, after);
        }
        return attempt;
    }

    private void Fault(NativeActivityFaultContext context, Exception error, ActivityInstance child)
    {
        var attempt = _active.Get(context);
        // A descendant can fault while other branches are running. Do not start
        // the next attempt until the direct child's completion callback fires.
        if (!attempt.Complete(SuperScopeOutcome.Faulted, error.GetType()) ||
            context.IsCancellationRequested || attempt.Number >= MaxAttempts ||
            error is SuperPolicyViolationException or OperationCanceledException)
            return;
        attempt.Retry = true;
        context.CancelChild(child);
        context.HandleFault();
    }

    private void Finish(NativeActivityContext context, ActivityInstance child)
    {
        var attempt = _active.Get(context);
        attempt.Complete(context.IsCancellationRequested || child.State != ActivityInstanceState.Closed
            ? SuperScopeOutcome.Canceled : SuperScopeOutcome.Closed);
        _active.Set(context, null!);
        _noPersist.Get(context).Exit(context);
        if (context.IsCancellationRequested) return;
        if (attempt.Retry) Schedule(context, child.Activity, attempt.Number + 1);
        else Next(context, child);
    }

    /// <inheritdoc />
    protected override void Abort(NativeActivityAbortContext context) =>
        _active.Get(context)?.Complete(SuperScopeOutcome.Aborted);

    private sealed class Attempt(int number, RunConfiguration? settings, ExtensionFailureTracker failures)
    {
        private readonly List<(ISuperScopeInterceptor Policy, Func<SuperScopeResult, SuperScopeAction> After)> _callbacks = new();
        private readonly Stopwatch _clock = new();
        internal int Number { get; } = number;
        internal bool Retry { get; set; }
        internal void Add(ISuperScopeInterceptor policy, Func<SuperScopeResult, SuperScopeAction> after) =>
            _callbacks.Add((policy, after));
        internal void Start() => _clock.Start();

        internal bool Complete(SuperScopeOutcome outcome, Type? fault = null)
        {
            if (_callbacks.Count == 0) return false;
            _clock.Stop();
            var result = new SuperScopeResult(outcome, _clock.Elapsed, fault);
            bool retry = false, failed = false;
            using var binding = new RuntimeScope(settings?.Runtime, settings);
            for (var i = _callbacks.Count - 1; i >= 0; i--)
            {
                var (policy, after) = _callbacks[i];
                try
                {
                    var action = after(result);
                    if (action == SuperScopeAction.Retry) retry = true;
                    else if (action != SuperScopeAction.Continue) throw new InvalidOperationException();
                    failures.RecordSuccess(policy, nameof(SuperScopeDecision.Wrap));
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
                {
                    // Continue unwinding without replacing a child's original fault.
                    failed = true;
                    failures.RecordFailure(policy, nameof(SuperScopeDecision.Wrap), DefaultDisplayName, ex,
                        includeMessage: false);
                }
            }
            _callbacks.Clear();
            return retry && !failed && settings?.Failed != true;
        }
    }
}

// Older executors can attach a participant after WF has collected its extensions.
// Publish that participant only within this workflow, without reflecting on each step.
internal sealed class ScopeBinding
{
    internal ExtensionDispatchTrackingParticipant? Fallback { get; set; }
}
