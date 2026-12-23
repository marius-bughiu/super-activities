using System.Diagnostics;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>
/// Keep one reusable sender for a pool. Service principal pools belong to a single workflow.
/// A different destination or delivery policy retires the sender after its last in-flight event.
/// The shared sender holds neither a settings reader nor a reference to a Robot.
/// </summary>
internal sealed class StandaloneSender
{
    internal static readonly StandaloneSender Shared = new();

    private readonly object _gate = new();
    private Entry? _current;

    internal Lease? Acquire(AppInsightsSettings settings, Action<string, TraceEventType> report,
        IActivitiesSettingsReader? configuration = null)
    {
        // Resolve even on a cache hit. An invalid profile must never fall back
        // to the sender that happened to be used by another workflow.
        var http = AppInsightsActivityExtension.ResolveHttp(configuration, report);
        if (http == null) return null;

        Entry? retire = null;
        Lease? lease = null;
        (string Message, TraceEventType Level)? diagnostic = null;
        lock (_gate)
        {
            var entry = _current;
            if (entry == null || !entry.Matches(settings, http))
            {
                var delivery = AppInsightsActivityExtension.CreateDelivery(settings,
                    (message, level) => diagnostic = (message, level), shared: true, configuration: configuration, http: http);
                if (delivery != null)
                {
                    if (entry is { Users: 0 }) retire = entry;
                    _current = entry = new Entry(settings, delivery, diagnostic?.Message);
                }
                else entry = null;
            }
            if (entry != null)
            {
                if (entry.Warning != null) diagnostic = (entry.Warning, TraceEventType.Warning);
                entry.Users++;
                lease = new Lease(this, entry);
            }
        }
        // Never call Robot code or wait for a flush while holding the cache lock.
        retire?.Delivery.Dispose();
        try
        {
            lease?.Delivery.Ingestion?.Register(configuration);
            if (diagnostic is { } message) report(message.Message, message.Level);
            return lease;
        }
        catch
        {
            lease?.Dispose();
            throw;
        }
    }

    internal void Retire()
    {
        Entry? retire;
        lock (_gate)
        {
            retire = _current is { Users: 0 } ? _current : null;
            _current = null;
        }
        retire?.Delivery.Dispose();
    }

    private void Release(Entry entry)
    {
        lock (_gate)
        {
            if (--entry.Users != 0 || entry == _current) return;
        }
        entry.Delivery.Dispose();
    }

    internal sealed class Entry(AppInsightsSettings settings, TelemetryDelivery delivery, string? warning)
    {
        internal readonly TelemetryDelivery Delivery = delivery;
        internal readonly string? Warning = warning;
        internal int Users;

        // The workflow scopes service principal credentials before reaching this cache.
        internal bool Matches(AppInsightsSettings other, OutboundHttp http) =>
            settings.InstrumentationKey == other.InstrumentationKey &&
            settings.Authentication == other.Authentication &&
            settings.TenantId == other.TenantId &&
            settings.ClientId == other.ClientId &&
            settings.OfflineStorage == other.OfflineStorage &&
            settings.FlushTimeoutSeconds == other.FlushTimeoutSeconds &&
            Delivery.Ingestion!.Http.SharesTransportWith(http);
    }

    internal sealed class Lease(StandaloneSender owner, Entry entry) : IDisposable
    {
        private StandaloneSender? _owner = owner;
        internal TelemetryDelivery Delivery => entry.Delivery;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(entry);
    }
}
