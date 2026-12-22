using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Super.Extensions;

/// <summary>A sealed snapshot. The host retains ownership of instances it supplied.</summary>
internal sealed class ExtensionRegistry : ReadOnlyCollection<IActivityExtension>
{
    private readonly int _hostCount;
    private int _released;

    internal readonly record struct Candidate(IActivityExtension Extension, bool? Match = null);
    private readonly Candidate[] _candidates;
    internal ReadOnlySpan<Candidate> Candidates => _candidates;

    private ExtensionRegistry(IActivityExtension[] entries, int hostCount) : base(entries)
    {
        _hostCount = hostCount;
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
        for (int i = _hostCount; i < Count; i++) Release(this[i]);
    }

    private static void Release(IActivityExtension extension)
    {
        if (extension is not IDisposable disposable) return;
        try { disposable.Dispose(); }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            RuntimeScope.Log($"failed to dispose extension {extension.GetType().FullName}: {ex.GetType().FullName}.",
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

        internal bool Contains(Type type) => _instances.Any(e => e.GetType() == type);

        internal void AddOwned(IActivityExtension instance)
        {
            if (TryAdd(instance)) _instances.Add(instance);
            else Release(instance);
        }

        private bool TryAdd(IActivityExtension instance)
        {
            var type = instance.GetType();
            if (!SuperExtensions.TryGetName(instance, out var name) || string.IsNullOrWhiteSpace(name))
            {
                RuntimeScope.Log($"failed to register extension {type.FullName}: its Name is missing or unreadable.",
                    TraceEventType.Warning);
                return false;
            }
            if (_names.TryAdd(name, type)) return true;

            var owner = _names[name];
            RuntimeScope.Log(
                $"skipped extension {type.FullName} ({type.Assembly.GetName().Name}): its name '{name}' is already used by {owner.FullName} ({owner.Assembly.GetName().Name}), which stays registered.",
                TraceEventType.Warning);
            return false;
        }

        internal ExtensionRegistry Seal() => new(_instances.ToArray(), _hostCount);
    }
}
