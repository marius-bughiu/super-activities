using System.Activities;
using System.Diagnostics;
using static Super.Coordination.Activities.Tests.Make;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// One job in its own process, started by BackendTests. It runs a scope several times on a real server and
/// writes when its body starts and ends. All processes of a machine share this timestamp.
/// </summary>
internal static class Program
{
    private static void Main(string[] arguments)
    {
        var (provider, resource) = (Enum.Parse<CoordinationProvider>(arguments[0]), arguments[1]);
        var (holders, rounds, hold, lease) = (int.Parse(arguments[2]), int.Parse(arguments[3]), int.Parse(arguments[4]), int.Parse(arguments[5]));
        var body = Step(() =>
        {
            Console.WriteLine($"enter {Stopwatch.GetTimestamp()}");
            Thread.Sleep(hold);
            Console.WriteLine($"exit {Stopwatch.GetTimestamp()}");
        });
        var scope = Backend.Scope(provider, resource, holders, lease, body);
        for (var round = 0; round < rounds; round++) WorkflowInvoker.Invoke(scope);
    }
}
