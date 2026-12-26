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
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<(bool Enter, long Time)> _events = [];
    private readonly List<string> _errors = [];

    internal Holder(string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(Holder).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, line) => Read(line.Data);
        _process.ErrorDataReceived += (_, line) => { lock (_errors) if (line.Data is not null) _errors.Add(line.Data); };
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>Waits until the body runs. Fails with the error of the process when that ends first.</summary>
    internal async Task Enters() => await await Task.WhenAny(_entered.Task, Finishes());

    /// <summary>Start times of the calls that tested the dependency behind an open circuit.</summary>
    internal HashSet<long> Tests { get; } = [];

    internal void Kill() => _process.Kill();

    internal async Task<IReadOnlyList<(bool Enter, long Time)>> Finishes()
    {
        await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
        return _process.ExitCode == 0 ? _events : throw new InvalidOperationException(string.Join('\n', _errors));
    }

    private void Read(string? line)
    {
        if (line?.Split(' ') is not [var what, var time]) return;
        if (what == "test")
        {
            Tests.Add(long.Parse(time));
            return;
        }
        lock (_events) _events.Add((what == "enter", long.Parse(time)));
        _entered.TrySetResult();
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill();
        _process.Dispose();
    }
}
