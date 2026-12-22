using System.Collections.Concurrent;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>Send log records as Application Insights custom events. No trace or metric providers are installed.</summary>
internal sealed class AzureMonitorEventSink : IAppInsightsEventSink, IDisposable
{
    private const string EventName = "microsoft.custom_event.name";
    private readonly DeliveryDiagnostics _diagnostics = new();
    private readonly SendingExporter _exporter;
    private readonly BatchLogRecordExportProcessor _processor;
    private readonly ILoggerFactory _factory;
    private readonly ILogger _logger;
    private readonly string _slot;
    private readonly string _cacheKey;
    private readonly bool _replacePipeline;
    private int _disposed;

    // Azure Monitor 1.10.0 caches transmitters by the literal connection string alone. An overlapping
    // workflow must not inherit another's credential, storage directory or response policy. Use
    // distinct ignored fields for active exporters, recycling slots after disposal to bound cache keys.
    private static readonly ConcurrentStack<string> FreeSlots = SharedSlots();

    private static ConcurrentStack<string> SharedSlots()
    {
        // The SDK can outlive every copy of this plugin. Share only framework types and
        // opaque slot IDs across load contexts. No sender, credential or endpoint lives here.
        const string key = "M.Super.AppInsights.Activities.AzureMonitor.SenderSlots.v1";
        var domain = AppDomain.CurrentDomain;
        // A plugin-local static lock cannot serialize first use by two different contexts.
        lock (string.Intern(key))
        {
            if (domain.GetData(key) is ConcurrentStack<string> shared) return shared;
            var slots = new ConcurrentStack<string>();
            domain.SetData(key, slots);
            return slots;
        }
    }

    internal static AzureMonitorEventSink Create(AppInsightsSettings settings, string connection,
        IActivitiesSettingsReader? configuration = null)
    {
        var normalized = AppInsightsIdentity.NormalizeAudience(settings, connection);
        var credential = AppInsightsIdentity.Create(settings, normalized, configuration);
        var storage = settings.OfflineStorage ? StorageDirectory(settings, normalized) : null;
        return new AzureMonitorEventSink(normalized, credential, storage);
    }

    internal static string StorageDirectory(AppInsightsSettings settings, string connection)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root)) throw new IOException("Local storage is unavailable.");
        var partition = string.Join("\n", connection, settings.Authentication, settings.TenantId, settings.ClientId);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(partition)));
        return Path.Combine(root, "Super.Activities", "AppInsights", hash);
    }

    internal AzureMonitorEventSink(string connection, TokenCredential? credential, string? storage,
        HttpPipelineTransport? transport = null)
    {
        if (AppContext.TryGetSwitch("Azure.Monitor.OpenTelemetry.EnableMultiEndpointRouting", out var routing) && routing)
            throw new AppInsightsIdentityException("App Insights requires Azure Monitor multi-endpoint routing to be disabled.");

        _replacePipeline = credential != null || transport != null ||
            AssemblyLoadContext.GetLoadContext(typeof(AzureMonitorEventSink).Assembly)!.IsCollectible;
        _slot = FreeSlots.TryPop(out var slot) ? slot : Guid.NewGuid().ToString("N");
        using var flow = SuppressFlow();
        try
        {
            _cacheKey = IsolatedConnection(connection, _slot);
            var options = new AzureMonitorExporterOptions
            {
                ConnectionString = _cacheKey,
                Credential = credential,
                SamplingRatio = 1.0F,
                TracesPerSecond = null,
                EnableTraceBasedLogsSampler = false,
                EnableLiveMetrics = false,
                EnablePerformanceCounters = false,
                EnableStandardMetrics = false,
                DisableOfflineStorage = storage == null,
                StorageDirectory = storage,
            };
            if (transport != null) options.Transport = transport;
            options.AddPolicy(_diagnostics, HttpPipelinePosition.PerCall);
            _exporter = new SendingExporter(new AzureMonitorLogExporter(options));
            _processor = new BatchLogRecordExportProcessor(_exporter);
            _factory = LoggerFactory.Create(b => b.AddOpenTelemetry(o =>
                o.AddProcessor(new EventTimeProcessor()).AddProcessor(_processor)));
            // A nonempty category would add a CategoryName dimension to every legacy event.
            _logger = _factory.CreateLogger(string.Empty);
        }
        catch
        {
            // Each successful construction step takes ownership of the previous one.
            if (_factory != null) _factory.Dispose();
            else if (_processor != null) _processor.Dispose();
            else _exporter?.Dispose();
            if (_exporter != null) ReleasePipeline();
            FreeSlots.Push(_slot);
            throw;
        }
    }

    internal object Lifetime => _processor;

    private static string IsolatedConnection(string connection, string slot)
    {
        // Only pass fields consumed by this logs exporter. Portal metadata can fill the full
        // 4,096-character allowance and cannot influence ingestion.
        var fields = connection.Split(';').Where(pair => pair.Split('=')[0].ToUpperInvariant() is
            "INSTRUMENTATIONKEY" or "INGESTIONENDPOINT" or "ENDPOINTSUFFIX" or "LOCATION" or "AADAUDIENCE");
        var result = string.Join(";", fields) + ";SuperSender=" + slot;
        if (result.Length > AppInsightsConnection.MaxLength)
            throw new AppInsightsIdentityException("The ingestion fields are too long for Azure Monitor. Shorten the endpoint or use the portal connection string.");
        return result;
    }

    public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties)
        => Emit(name, properties, null);

    public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties, DateTime eventTime)
        => Emit(name, properties, eventTime);

    private void Emit(string name, IReadOnlyDictionary<string, string> properties, DateTime? eventTime)
    {
        var attributes = new EventAttributes(properties.Count + 1, eventTime);
        foreach (var (key, value) in properties)
        {
            // The exporter interprets these log attributes as routing, identity or event metadata.
            // User properties must not select the destination, event kind or name.
            var dimension = Reserved(key) ? AppInsightsDimensions.LegacyPropertyPrefix + key : key;
            attributes.Add(new(dimension, value));
        }
        attributes.Add(new(EventName, name));
        _logger.Log(LogLevel.Information, default, attributes, null, static (_, _) => string.Empty);
    }

    // ILogger timestamps the log call. OpenTelemetry exposes its original state to synchronous
    // processors before the batch processor copies the dimensions. Keep time outside the keys
    // so a user property cannot override it or leak a timestamp into another event.
    private sealed class EventAttributes(int capacity, DateTime? eventTime)
        : List<KeyValuePair<string, object?>>(capacity)
    {
        internal DateTime? EventTime { get; } = eventTime;
    }

    private sealed class EventTimeProcessor : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord record)
        {
            if (record.Attributes is EventAttributes { EventTime: { } time })
                record.Timestamp = time;
        }
    }

    private static bool Reserved(string key) =>
        key.StartsWith("microsoft.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("ai.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("uipath.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(AppInsightsDimensions.LegacyPropertyPrefix, StringComparison.OrdinalIgnoreCase) ||
        key is "{OriginalFormat}" or "enduser.id" or "enduser.pseudo.id" or "user_agent.original";

    // Only the delivery worker may block here. The processor's boolean result alone cannot
    // distinguish an HTTP rejection from a successful send.
    public void Flush() => _diagnostics.CheckFlush(_processor.ForceFlush() && _exporter.WaitForSend());

    // OpenTelemetry 1.18 reports the queue drained as soon as the last log record has
    // been enumerated. Hold this lock through Export so Flush also observes the HTTP
    // result. Only the two background workers take it, never a workflow callback.
    private sealed class SendingExporter(AzureMonitorLogExporter inner) : BaseExporter<LogRecord>
    {
        private readonly object _gate = new();
        private bool _failed;

        public override ExportResult Export(in Batch<LogRecord> batch)
        {
            lock (_gate)
            {
                var result = inner.Export(batch);
                _failed |= result == ExportResult.Failure;
                return result;
            }
        }

        internal bool WaitForSend()
        {
            lock (_gate)
            {
                var failed = _failed;
                _failed = false;
                return !failed;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _factory.Dispose();
        using var flow = SuppressFlow();
        ReleasePipeline();
        FreeSlots.Push(_slot);
    }

    // The SDK keeps even a disposed transmitter until its next use. Replace the cached
    // pipeline before giving the slot back so it cannot retain credentials, tokens, an
    // HTTP policy from a collectible plugin or that workflow's execution context.
    private void ReleasePipeline()
    {
        if (!_replacePipeline) return;
        using var empty = new AzureMonitorLogExporter(new AzureMonitorExporterOptions
        {
            ConnectionString = _cacheKey,
            DisableOfflineStorage = true,
            EnableLiveMetrics = false,
        });
    }

    private static AsyncFlowControl? SuppressFlow() =>
        ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
}
