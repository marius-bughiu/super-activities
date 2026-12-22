using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Super.Extensions;

/// <summary>A sealed list for one dispatcher. The host retains ownership of instances it supplied.</summary>
internal sealed class ExtensionRegistry : ReadOnlyCollection<IActivityExtension>
{
    private readonly int _hostCount;
    private int _released;

    private ExtensionRegistry(IActivityExtension[] entries, int hostCount) : base(entries) => _hostCount = hostCount;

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
