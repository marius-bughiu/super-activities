using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Super.Extensions;

/// <summary>A sealed snapshot. The host retains ownership of instances it supplied.</summary>
internal sealed class ExtensionRegistry : ReadOnlyCollection<IActivityExtension>
{
    private readonly IActivityExtension[] _owned;
    private int _released;

    internal readonly record struct Candidate(IActivityExtension Extension, bool? Match = null);
    private readonly Candidate[] _candidates;
    internal ReadOnlySpan<Candidate> Candidates => _candidates;
    internal IProvenanceSource? Provenance { get; }

    private ExtensionRegistry(IActivityExtension[] entries, IActivityExtension[] owned) : base(entries)
    {
        _owned = owned;
        Provenance = Array.Find(entries, static e => e is IProvenanceSource) as IProvenanceSource;
        // A host can reuse this registry across invocations. Each dispatcher refines a
        // private copy only when a static filter returns a decision for a definition.
        _candidates = Array.ConvertAll(entries, static extension => new Candidate(extension));
    }

    internal static ExtensionRegistry ForHost(IEnumerable<IActivityExtension> instances)
    {
        ArgumentNullException.ThrowIfNull(instances);
        return new Builder(instances).Seal();
    }

    internal void ReleaseOwned()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        foreach (var extension in _owned) Release(extension);
    }

    private static void Release(object extension)
    {
        if (extension is not IDisposable disposable) return;
        try { disposable.Dispose(); }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            RunHealth.Warn("SUPER-D014", $"failed to dispose extension {extension.GetType().FullName}: {ex.GetType().FullName}.",
                TraceEventType.Warning);
        }
    }

    internal sealed class Builder
    {
        private readonly List<IActivityExtension> _instances = new();
        private readonly Dictionary<string, Type> _names = new(StringComparer.Ordinal);
        private readonly int _hostCount;

        internal Builder(IEnumerable<IActivityExtension> supplied)
        {
            foreach (var instance in supplied)
            {
                ArgumentNullException.ThrowIfNull(instance);
                if (TryAdd(instance)) _instances.Add(instance);
            }
            _hostCount = _instances.Count;
        }

        internal bool Contains(Type type) => _instances.Any(e => ExtensionDiscovery.ImplementationType(e) == type);

        internal void AddOwned(object implementation)
        {
            // A failing capability or order getter must not leak the discovered instance.
            try
            {
#pragma warning disable SUPEREXP001
                var instance = implementation as IActivityExtension ?? new ObserverAdapter((IActivityObserver)implementation);
#pragma warning restore SUPEREXP001
                if (TryAdd(instance))
                {
                    _instances.Add(instance);
                    return;
                }
            }
            catch
            {
                Release(implementation);
                throw;
            }
            Release(implementation);
        }

        private bool TryAdd(IActivityExtension instance)
        {
            var type = ExtensionDiscovery.ImplementationType(instance);
            if (!SuperExtensions.TryGetName(instance, out var name) || string.IsNullOrWhiteSpace(name))
            {
                RunHealth.Warn("SUPER-D014", $"failed to register extension {type.FullName}: its Name is missing or unreadable.",
                    TraceEventType.Warning);
                return false;
            }
            if (_names.TryAdd(name, type)) return true;

            var owner = _names[name];
            RunHealth.Warn("SUPER-D014",
                $"skipped extension {type.FullName} ({type.Assembly.GetName().Name}): its name '{name}' is already used by {owner.FullName} ({owner.Assembly.GetName().Name}), which stays registered.",
                TraceEventType.Warning);
            return false;
        }

        internal ExtensionRegistry Seal()
        {
            // Keep ownership independent of callback order. OrderBy is stable for ties.
            var owned = _instances.Skip(_hostCount).ToArray();
            var ordered = _instances.OrderBy(static e => e is ObserverAdapter adapter ? adapter.Order : 0);
            return new ExtensionRegistry(ordered.ToArray(), owned);
        }
    }
}
