using System.Activities;
using System.Diagnostics;
using System.Reflection;
using System.Security;
using Xunit.Sdk;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// Real servers for BackendTests. Each provider has a variable with its connection string, for example
/// SUPER_COORDINATION_REDIS. See docs/coordination-stores.md.
/// </summary>
internal static class Backend
{
    private static string Variable(CoordinationProvider provider) => $"SUPER_COORDINATION_{provider}".ToUpperInvariant();

    internal static string Connection(CoordinationProvider provider) => Environment.GetEnvironmentVariable(Variable(provider)) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"{Variable(provider)} is not set, but this run requires it.");

    /// <summary>A reason to skip the tests. CI lists the providers that it must not skip.</summary>
    internal static string? Missing(CoordinationProvider provider) =>
        Environment.GetEnvironmentVariable(Variable(provider)) is { Length: > 0 } ||
        Environment.GetEnvironmentVariable("SUPER_COORDINATION_REQUIRED")?.Split(',').Contains(provider.ToString()) == true
            ? null : $"No server. Set {Variable(provider)} to a connection string.";

    /// <summary>A lock, a semaphore for several holders or, for none, a step that runs once.</summary>
    internal static CoordinationScope Scope(CoordinationProvider provider, string resource, int holders, int lease, Activity body)
    {
        CoordinationScope scope = holders switch
        {
            0 => new RunOnce { Key = resource },
            1 => new LockScope { Resource = resource },
            _ => new SemaphoreScope { Resource = resource, MaxHolders = holders }
        };
        scope.Provider = provider;
        scope.ConnectionString = new InArgument<SecureString>(_ => Make.Secret(Connection(provider)));
        scope.LeaseDuration = TimeSpan.FromSeconds(lease);
        scope.Body = Make.Body(body);
        return scope;
    }

    /// <summary>Starts Program in another process. It inherits the variables of this one.</summary>
    /// <param name="start">Time of the first step on the clock of the machine, for processes that must ask together.</param>
    internal static Holder Start(CoordinationProvider provider, string resource, int holders, int rounds, int hold, int lease, long start = 0) =>
        new([provider.ToString(), resource, $"{holders}", $"{rounds}", $"{hold}", $"{lease}", $"{start}"]);

    /// <summary>Starts a process that writes a line for each permit until the given time.</summary>
    internal static Holder StartLimit(CoordinationProvider provider, string resource, long end) =>
        new(["limit", provider.ToString(), resource, $"{end}"]);

    /// <summary>Starts a process that calls a dependency until the given time. All calls that end before the repair fail.</summary>
    internal static Holder StartCircuit(CoordinationProvider provider, string resource, int hold, long repaired, long end) =>
        new(["circuit", provider.ToString(), resource, $"{hold}", $"{repaired}", $"{end}"]);

    internal static WorkflowInvoker GetCircuit(CoordinationProvider provider, string resource) => new(new GetCircuitState
    {
        Provider = provider,
        Resource = resource,
        ConnectionString = new InArgument<SecureString>(_ => Make.Secret(Connection(provider)))
    });

    internal static (CircuitState State, TimeSpan RetryAfter) ReadCircuit(WorkflowInvoker get, TimeSpan timeout)
    {
        IDictionary<string, object> values;
        try { values = get.Invoke(timeout); }
        catch (Exception error)
        {
            // A driver or workflow exception can include the connection or the resource.
            throw new InvalidOperationException($"Takeover circuit state read failed ({error.GetType().Name}).");
        }
        return ((CircuitState)values["State"], (TimeSpan)values["RetryAfter"]);
    }

    // The dependency exception survives a failed report. Wait only for a break the server actually recorded.
    internal static async Task WaitForHalfOpen(WorkflowInvoker get, Clock clock)
    {
        var end = clock.Now + Job.Limit;
        var (state, retry) = ReadCircuit(get, Job.Limit);
        for (var reads = 1; state == CircuitState.Open && reads < 5; reads++)
        {
            // The server clock can still be a tick short at the end of the break.
            var delay = TimeSpan.FromMilliseconds(Math.Max(50, retry.TotalMilliseconds));
            if (delay >= end - clock.Now) break;
            await clock.Delay(delay, default);
            var left = end - clock.Now;
            if (left <= TimeSpan.Zero) break;
            (state, retry) = ReadCircuit(get, left);
        }
        if (state == CircuitState.HalfOpen && retry == TimeSpan.Zero) return;
        if (state == CircuitState.HalfOpen)
            throw new InvalidOperationException($"Takeover setup found another half-open tester. RetryAfter {retry}.");
        if (state == CircuitState.Open)
            throw new TimeoutException($"Takeover setup still found the circuit Open. RetryAfter {retry}.");
        throw new InvalidOperationException($"Takeover setup found the circuit {state}. No break was observed after the dependency failure.");
    }

    internal static RateLimitScope Limit(CoordinationProvider provider, string resource, Activity body) => new()
    {
        Provider = provider,
        ConnectionString = new InArgument<SecureString>(_ => Make.Secret(Connection(provider))),
        Resource = resource,
        Permits = 10,
        Interval = TimeSpan.FromSeconds(3),
        WaitTimeout = TimeSpan.FromSeconds(10),
        Body = Make.Body(body)
    };

    internal static CircuitBreakerScope Circuit(CoordinationProvider provider, string resource, int threshold, Activity body) => new()
    {
        Provider = provider,
        ConnectionString = new InArgument<SecureString>(_ => Make.Secret(Connection(provider))),
        Resource = resource,
        FailureThreshold = threshold,
        BreakDuration = TimeSpan.FromSeconds(2),
        LeaseDuration = TimeSpan.FromSeconds(5),
        Body = Make.Body(body)
    };
}

/// <summary>What the dependency behind a circuit throws while it is broken.</summary>
internal sealed class DependencyException : Exception;

/// <summary>Runs a theory on the server of one provider, or shows why it was skipped.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
internal sealed class BackendAttribute : DataAttribute
{
    private readonly object[] _values;

    public BackendAttribute(CoordinationProvider provider, params object[] values)
    {
        _values = [provider, .. values];
        Skip = Backend.Missing(provider);
    }

    public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [_values];
}

/// <summary>A second job. Its body can be observed and its process killed.</summary>
internal sealed class Holder : IDisposable
{
    private readonly Process _process;
    private readonly JobOutput _output = new();

    internal Holder(string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(Holder).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, line) => _output.Read(line.Data);
        _process.Start();
        _process.BeginOutputReadLine();
        // Drain stderr, but never include arbitrary child or driver messages in a test failure.
        _process.BeginErrorReadLine();
    }

    internal Task Enters(bool requireTest = false) => _output.Enters(requireTest);

    internal bool HasExited => _process.HasExited;

    /// <summary>Start times of the calls that tested the dependency behind an open circuit.</summary>
    internal HashSet<long> Tests => _output.Tests;

    internal void Kill() => _process.Kill();

    internal async Task<IReadOnlyList<(bool Enter, long Time)>> Finishes()
    {
        await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
        return _process.ExitCode == 0 ? _output.Events : throw new InvalidOperationException($"Child exited with code {_process.ExitCode}.");
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill();
        _process.Dispose();
    }
}

/// <summary>Program writes "test" immediately before "enter" with the same timestamp for a half-open call.</summary>
internal sealed class JobOutput
{
    private enum Entry { None, Body, Test }
    private readonly TaskCompletionSource<Entry> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal List<(bool Enter, long Time)> Events { get; } = [];
    internal HashSet<long> Tests { get; } = [];

    internal void Read(string? line)
    {
        if (line is null) _entered.TrySetResult(Entry.None);
        if (line?.Split(' ') is not [var what, var value] || !long.TryParse(value, out var time)) return;
        if (what == "test") Tests.Add(time);
        if (what is not ("enter" or "exit")) return;
        Events.Add((what == "enter", time));
        if (what == "enter") _entered.TrySetResult(Tests.Contains(time) ? Entry.Test : Entry.Body);
    }

    internal async Task Enters(bool requireTest = false)
    {
        Entry entry;
        try { entry = await _entered.Task.WaitAsync(Job.Limit); }
        catch (TimeoutException) { throw new TimeoutException($"Child did not enter its body within {Job.Limit.TotalSeconds} s."); }
        if (entry == Entry.None) throw new InvalidOperationException("Child output ended before body entry.");
        if (requireTest && entry != Entry.Test)
            throw new InvalidOperationException("Takeover setup failed. The child entered without a matching half-open test marker.");
    }
}
