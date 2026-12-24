using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Super.Extensions;

// A collectible sink may use a shared copy of Extensions. Tie cleanup to the sink's own
// load context and avoid a process event rooting a collectible assembly.
internal sealed class SinkShutdown
{
    private static readonly ConditionalWeakTable<AssemblyLoadContext, SinkShutdown> Groups = new();
    private static readonly AssemblyLoadContext Runtime = AssemblyLoadContext.GetLoadContext(typeof(SinkShutdown).Assembly)!;
    private static bool _exiting;
    private readonly ConditionalWeakTable<SinkPipeline, object> _live = new();
    private bool _stopping;

    static SinkShutdown()
    {
        // Unloading precedes ProcessExit. A plugin created before the default context
        // can also receive its notification first (see OnUnload).
        var lifetime = Runtime.IsCollectible ? Runtime : AssemblyLoadContext.Default;
        lifetime.Unloading += _ => ShutdownAll();
        if (!Runtime.IsCollectible) AppDomain.CurrentDomain.ProcessExit += (_, _) => ShutdownAll();
    }

    internal static SinkShutdown For(ISink sink)
    {
        var context = AssemblyLoadContext.GetLoadContext(sink.GetType().Assembly)!;
        if (!context.IsCollectible) context = Runtime;
        lock (Groups)
        {
            if (Groups.TryGetValue(context, out var group)) return group;
            group = new SinkShutdown();
            Groups.Add(context, group);
            if (context != Runtime) context.Unloading += group.OnUnload;
            return group;
        }
    }

    internal void Register(SinkPipeline pipeline)
    {
        lock (Groups)
        {
            if (!_stopping && !_exiting)
            {
                _live.Add(pipeline, this);
                return;
            }
        }
        pipeline.BeginClose();
    }

    internal void Unregister(SinkPipeline pipeline) => _live.Remove(pipeline);

    private static void ShutdownAll()
    {
        SinkPipeline[] clients;
        lock (Groups)
        {
            if (_exiting) return;
            _exiting = true;
            clients = Groups.Where(group => !group.Value._stopping)
                .SelectMany(group => group.Value._live.Select(entry => entry.Key)).ToArray();
        }
        Drain(clients);
    }

    private void OnUnload(AssemblyLoadContext context)
    {
        if (IsProcessExit())
        {
            ShutdownAll();
            return;
        }
        SinkPipeline[] clients;
        lock (Groups)
        {
            if (_stopping || _exiting) return;
            _stopping = true;
            clients = _live.Select(entry => entry.Key).ToArray();
        }
        Drain(clients);
    }

    // On .NET 6–10 Environment.HasShutdownStarted stays false even during process exit.
    // A runtime-initiated process unload and an ordinary plugin unload carry the same
    // arguments. Recognize the runtime's process notification without calling private
    // APIs or logging the stack. On an unknown runtime, keep ordinary unload isolation.
    private static bool IsProcessExit()
    {
        try
        {
            return new StackTrace(false).GetFrames().Any(frame =>
                frame.GetMethod() is { Name: "OnProcessExit" } method &&
                method.DeclaringType == typeof(AssemblyLoadContext));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    /// <param name="ends">Whether the time for the last warnings is also for the sinks themselves, which can write some before they end.</param>
    internal static void Drain(SinkPipeline[] clients, bool ends = false)
    {
        long start = Environment.TickCount64;
        // All workers get their close request before any wait. Deadlines share the same origin. A wait for one sink runs
        // during the time of the others, so it must not count against them.
        var closing = Array.ConvertAll(clients, client => (Client: client, Start: client.BeginClose(start)));
        // A warning that hangs must not keep the next sink from learning that its time is over, so they all come last.
        var warnings = new List<Task>();
        foreach (var (client, began) in closing.OrderBy(item => item.Client.DrainTimeout)) warnings.Add(client.FinishShutdown(began));
        SinkPipeline.AwaitLog(ends ? warnings.Concat(clients.Select(client => client.Completion)) : warnings);
    }
}
