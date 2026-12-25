using System.Activities;
using System.Diagnostics;
using static Super.Coordination.Activities.Tests.Make;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// One job in its own process, started by BackendTests. It runs a scope several times on a real server and
/// writes when its body starts and ends. All processes of a machine share this timestamp. NativePackageTests
/// start it for another check.
/// </summary>
internal static class Program
{
    private static void Main(string[] arguments)
    {
        if (arguments is ["native", var client])
        {
            NativePackageTests.FindNetworkLibrary(client);
            return;
        }
        if (arguments is ["limit", var limited, var bucket, var until])
        {
            var step = Step(() => Console.WriteLine($"enter {Stopwatch.GetTimestamp()}"));
            while (Stopwatch.GetTimestamp() < long.Parse(until))
                WorkflowInvoker.Invoke(Backend.Limit(Enum.Parse<CoordinationProvider>(limited), bucket, step));
            return;
        }
        if (arguments is ["circuit", var broken, var circuit, var call, var repaired, var end])
        {
            Call(Enum.Parse<CoordinationProvider>(broken), circuit, int.Parse(call), long.Parse(repaired), long.Parse(end));
            return;
        }
        var (provider, resource) = (Enum.Parse<CoordinationProvider>(arguments[0]), arguments[1]);
        var (holders, rounds, hold, lease) = (int.Parse(arguments[2]), int.Parse(arguments[3]), int.Parse(arguments[4]), int.Parse(arguments[5]));
        var body = Step(() =>
        {
            Console.WriteLine($"enter {Stopwatch.GetTimestamp()}");
            Thread.Sleep(hold);
            Console.WriteLine($"exit {Stopwatch.GetTimestamp()}");
        });
        for (var round = 0; round < rounds; round++)
        {
            // All processes ask for the next step at the same moment.
            if (holders == 0) Thread.Sleep(Math.Max(0, (int)Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(),
                long.Parse(arguments[6]) + round * Stopwatch.Frequency / 2).TotalMilliseconds));
            WorkflowInvoker.Invoke(Backend.Scope(provider, holders == 0 ? $"{resource} {round}" : resource, holders, lease, body));
        }
    }

    private static void Call(CoordinationProvider provider, string circuit, int hold, long repaired, long end)
    {
        var body = Step(() =>
        {
            Console.WriteLine($"enter {Stopwatch.GetTimestamp()}");
            Thread.Sleep(hold);
            var time = Stopwatch.GetTimestamp();
            Console.WriteLine($"exit {time}");
            if (time < repaired) throw new DependencyException();
        });
        do
        {
            try { WorkflowInvoker.Invoke(Backend.Circuit(provider, circuit, threshold: 5, body)); }
            catch (DependencyException) { }
            catch (CircuitOpenException) { Thread.Sleep(50); }
        }
        while (Stopwatch.GetTimestamp() < end);
    }
}
