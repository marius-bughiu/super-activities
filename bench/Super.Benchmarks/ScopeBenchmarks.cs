using System.Activities;
using System.Activities.Statements;
using BenchmarkDotNet.Attributes;
using Super.Extensions;

namespace Super.Benchmarks;

// Each operation invokes a complete workflow without tracking or host extensions.
// The runner subtracts Sequence before dividing by the number of direct children.
[MemoryDiagnoser]
public class ScopeBenchmarks
{
    [Params(100)]
    public int Steps { get; set; } = 100;

    private WorkflowInvoker _sequence = null!;
    private WorkflowInvoker _scope = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Check both definitions separately so no counters run in the measured bodies.
        var visited = new List<int>();
        var (sequence, scope) = Hosts(i => new CheckingStep(i, visited));
        foreach (var host in new[] { sequence, scope })
        {
            visited.Clear();
            host.Invoke();
            if (!visited.SequenceEqual(Enumerable.Range(0, Steps)))
                throw new InvalidOperationException("Each direct child must run exactly once in order.");
        }

        (_sequence, _scope) = Hosts(_ => new Step());
        _sequence.Invoke();
        _scope.Invoke();
    }

    [Benchmark(Baseline = true)] public void Sequence() => _sequence.Invoke();
    [Benchmark] public void NoInterceptors() => _scope.Invoke();

    private (WorkflowInvoker, WorkflowInvoker) Hosts(Func<int, Activity> step)
    {
        var sequence = new Sequence();
        var scope = new SuperScope();
        for (int i = 0; i < Steps; i++)
        {
            sequence.Activities.Add(step(i));
            scope.Activities.Add(step(i));
        }
        return (new WorkflowInvoker(sequence), new WorkflowInvoker(scope));
    }

    private sealed class CheckingStep(int index, List<int> visited) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => visited.Add(index);
    }

    private sealed class Step : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) { }
    }
}
