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
        // The default context raises Unloading before ProcessExit. Coordinate all contexts
        // that share this runtime now, before their individual handlers could wait in turn.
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
            clients = Groups.SelectMany(group => group.Value._live.Select(entry => entry.Key)).ToArray();
        }
        Drain(clients);
    }

    private void OnUnload(AssemblyLoadContext context)
    {
        SinkPipeline[] clients;
        lock (Groups)
        {
            if (_stopping || _exiting) return;
            _stopping = true;
            clients = _live.Select(entry => entry.Key).ToArray();
        }
        Drain(clients);
    }

    private static void Drain(SinkPipeline[] clients)
    {
        long start = Environment.TickCount64;
        // All workers get their close request before any wait. Deadlines share the same origin.
        foreach (var client in clients) client.BeginClose();
        foreach (var client in clients.OrderBy(client => client.DrainTimeout)) client.FinishShutdown(start);
    }
}
