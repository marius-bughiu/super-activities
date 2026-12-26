using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends spans as Application Insights requests, dependencies and exceptions, and log records as custom events.
/// Its providers listen to nothing in the host. One worker makes all calls.
/// </summary>
internal sealed class AzureMonitorEventSink : IAppInsightsEventSink, IDisposable
{
    private const string EventName = "microsoft.custom_event.name";
    // The SDK's batch processor drops further records without an error once this many wait.
    private const int QueueSize = 2048;
    private readonly DeliveryDiagnostics _diagnostics = new();
    private readonly AzureMonitorExporterOptions _options;
    private readonly AzureMonitorLogExporter _anchor;
    private readonly List<Activity> _spans = [];
    private Channel? _channel;
    private bool _failed;
    private int _records;
    private readonly string _slot;
    private readonly string _cacheKey;
    private readonly bool _replacePipeline;
    private HttpClientTransport? _ownedIngestion;
    private HttpClientTransport? _ownedIdentity;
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
        OutboundHttp http, IActivitiesSettingsReader? configuration)
    {
        var normalized = AppInsightsIdentity.NormalizeAudience(settings, connection);
        var storage = settings.OfflineStorage ? StorageDirectory(settings, normalized, http.StoragePartition) : null;
        var ingestion = new AzureProfileTransport(http.CreateClient());
        HttpClientTransport? identity = null;
        try
        {
            // Authentication is a separate pipeline. Never present the collector's
            // client certificate to a token service or proxy the IMDS endpoint.
            if (AppInsightsIdentity.RequiresCredential(settings))
                identity = new AzureProfileTransport(http.CreateIdentityClient());
            var credential = AppInsightsIdentity.Create(settings, normalized, configuration, identity);
            return new AzureMonitorEventSink(normalized, credential, storage, ingestion)
            {
                _ownedIngestion = ingestion,
                _ownedIdentity = identity,
            };
        }
        catch
        {
            identity?.Dispose();
            ingestion.Dispose();
            throw;
        }
    }

    internal static string StorageDirectory(AppInsightsSettings settings, string connection, string? profile = null)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root)) throw new IOException("Local storage is unavailable.");
        var partition = string.Join("\n", connection, settings.Authentication, settings.TenantId, settings.ClientId);
        // Keep the existing default partition. A different outbound policy must
        // never replay a previous sender's files through its own proxy or identity.
        if (profile != null) partition += "\n" + profile;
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
            _options = new AzureMonitorExporterOptions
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
            AzureProfileTransport.Apply(_options, transport);
            _options.AddPolicy(_diagnostics, HttpPipelinePosition.PerCall);
            // Exporters with the same connection string share one HTTP pipeline. Hold it while the
            // sink lives and report a configuration that Azure rejects before the first item.
            _anchor = new AzureMonitorLogExporter(_options);
        }
        catch
        {
            FreeSlots.Push(_slot);
            throw;
        }
    }

    /// <summary>
    /// The SDK reads this standard variable for every provider that it builds. A disabled provider discards log
    /// records without an error and gives the trace exporter no role.
    /// </summary>
    internal static bool SdkDisabled =>
        bool.TryParse(Environment.GetEnvironmentVariable("OTEL_SDK_DISABLED"), out bool disabled) && disabled;

    /// <summary>The role of the last items, or null before the first one.</summary>
    internal CloudRole? Role => _channel?.Role;

    /// <summary>Stays reachable for as long as the SDK's batch thread can still send.</summary>
    internal object Lifetime { get; } = new();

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
        => TrackEvent(name, properties, null, null);

    public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties, DateTime eventTime)
        => TrackEvent(name, properties, eventTime, null);

    /// <returns>Number of fields that were too long.</returns>
    internal int TrackEvent(string name, IReadOnlyDictionary<string, string> properties, DateTime? eventTime, TelemetryOrigin? origin)
    {
        var role = origin?.Role ?? _channel?.Role ?? CloudRole.Unknown;
        var fields = new FieldLimits();
        name = fields.Column("name", name, FieldLimits.EventName);
        var operation = origin?.Operation is { } process ? fields.Column("operation_Name", process, FieldLimits.Name) : null;
        fields.Add(role);
        var attributes = new EventAttributes(properties.Count + 2, eventTime, origin?.Trace);
        // The exporter interprets some log attributes as routing, identity or event metadata.
        // User properties must not select the destination, event kind or name.
        attributes.AddRange(fields.Dimensions(properties.Select(static pair => new KeyValuePair<string, object?>(Dimension(pair.Key), pair.Value))));
        attributes.Add(new(EventName, name));
        if (operation != null) attributes.Add(new(SpanActivity.OperationName, operation));
        var channel = ChannelFor(role);
        // One span can have many events, so a batch of spans can need more room than the processor has.
        if (_records == QueueSize) Drain();
        _records++;
        channel.Logger.Log(LogLevel.Information, default, attributes, null, static (_, _) => string.Empty);
        return fields.Count;
    }

    /// <summary>Keep a converted span for the next <see cref="Flush"/>.</summary>
    internal void TrackSpan(Activity span, CloudRole role)
    {
        ChannelFor(role);
        _spans.Add(span);
    }

    // The role belongs to an exporter for its whole life. A run keeps its role, except before Super Initialize
    // has supplied the job, but a host can share one sink between runs.
    private Channel ChannelFor(CloudRole role)
    {
        // The variable can change during a job. Report a failure rather than an export that never happened, or one
        // that the owner of the variable no longer wants.
        if (SdkDisabled) throw new InvalidOperationException("The OpenTelemetry SDK is disabled.");
        if (_channel?.Role == role) return _channel;
        Drain();
        using var flow = SuppressFlow();
        _channel?.Dispose();
        _channel = null;
        return _channel = new Channel(_options, role, Lifetime);
    }

    // ILogger timestamps the log call. OpenTelemetry exposes its original state to synchronous
    // processors before the batch processor copies the dimensions. Keep time outside the keys
    // so a user property cannot override it or leak a timestamp into another event.
    private sealed class EventAttributes(int capacity, DateTime? eventTime, TraceContext? trace)
        : List<KeyValuePair<string, object?>>(capacity)
    {
        internal DateTime? EventTime { get; } = eventTime;
        internal TraceContext? Trace { get; } = trace;
    }

    private sealed class EventContextProcessor : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord record)
        {
            if (record.Attributes is not EventAttributes attributes) return;
            if (attributes.EventTime is { } time) record.Timestamp = time;
            if (attributes.Trace is not { } trace) return;
            record.TraceId = ActivityTraceId.CreateFromString(trace.TraceId);
            record.SpanId = ActivitySpanId.CreateFromString(trace.SpanId);
            record.TraceFlags = (ActivityTraceFlags)(trace.Flags & TraceContext.SampledFlag);
        }
    }

    /// <summary>The key for a name that a workflow chose.</summary>
    internal static string Dimension(string key) => Reserved(key) ? AppInsightsDimensions.LegacyPropertyPrefix + key : key;

    private static bool Reserved(string key) =>
        key.StartsWith("microsoft.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("ai.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("uipath.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(AppInsightsDimensions.LegacyPropertyPrefix, StringComparison.OrdinalIgnoreCase) ||
        key is "{OriginalFormat}" or "enduser.id" or "enduser.pseudo.id" or "user_agent.original";

    // Only the delivery worker may block here. The processor's boolean result alone cannot
    // distinguish an HTTP rejection from a successful send.
    public void Flush()
    {
        Drain();
        var failed = _failed;
        _failed = false;
        _diagnostics.CheckFlush(!failed);
    }

    private void Drain()
    {
        if (_channel == null) return;
        _records = 0;
        _failed |= !_channel.Send(_spans);
        _spans.Clear();
    }

    /// <summary>The exporters of one cloud role, which cannot change later.</summary>
    private sealed class Channel : IDisposable
    {
        private readonly AzureMonitorExporterOptions _options;
        private readonly SendingExporter _exporter;
        private readonly BatchLogRecordExportProcessor _processor;
        private readonly ILoggerFactory _factory;
        // Has no sources. An exporter reads its role from its provider, but finished spans do not pass through one.
        private TracerProvider? _holder;
        private AzureMonitorTraceExporter? _traces;

        internal CloudRole Role { get; }
        internal ILogger Logger { get; }

        internal Channel(AzureMonitorExporterOptions options, CloudRole role, object lifetime)
        {
            _options = options;
            Role = role;
            var logs = new AzureMonitorLogExporter(options);
            _exporter = new SendingExporter(logs, lifetime);
            _processor = new BatchLogRecordExportProcessor(_exporter, maxQueueSize: QueueSize);
            try
            {
                _factory = LoggerFactory.Create(b => b.AddOpenTelemetry(o => o.SetResourceBuilder(role.Resource())
                    .AddProcessor(new EventContextProcessor()).AddProcessor(_processor).AddProcessor(new LogHolder(logs))));
            }
            catch
            {
                _processor.Dispose();
                logs.Dispose();
                throw;
            }
            // A nonempty category would add a CategoryName dimension to every event.
            Logger = _factory.CreateLogger(string.Empty);
        }

        internal bool Send(List<Activity> spans)
        {
            // Events that the log queue has already accepted still leave below.
            bool sent = spans.Count == 0 || !SdkDisabled && Export(spans);
            return _processor.ForceFlush() && _exporter.WaitForSend() && sent;
        }

        private bool Export(List<Activity> spans)
        {
            _holder ??= Sdk.CreateTracerProviderBuilder().SetResourceBuilder(Role.Resource())
                .AddProcessor(new SimpleActivityExportProcessor(_traces = new AzureMonitorTraceExporter(_options))).Build();
            using var quiet = SuppressInstrumentationScope.Begin();
            return _traces!.Export(new Batch<Activity>(spans.ToArray(), spans.Count)) == ExportResult.Success;
        }

        public void Dispose()
        {
            _factory.Dispose();
            _holder?.Dispose();
        }
    }

    // The provider passes its resource to the exporter of each processor, but not to one inside a wrapper.
    // It also disposes this exporter after the batch processor has sent the rest.
    private sealed class LogHolder(AzureMonitorLogExporter exporter) : BaseExportProcessor<LogRecord>(exporter)
    {
        protected override void OnExport(LogRecord data) { }
    }

    // OpenTelemetry 1.18 reports the queue drained as soon as the last log record has
    // been enumerated. Hold this lock through Export so Flush also observes the HTTP
    // result. Only the two background workers take it, never a workflow callback.
    private sealed class SendingExporter(AzureMonitorLogExporter inner, object lifetime) : BaseExporter<LogRecord>
    {
        // The SDK's thread keeps this exporter reachable, and through it the owner of the sink.
        private readonly object _lifetime = lifetime;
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
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            _channel?.Dispose();
            _anchor.Dispose();
            using var flow = SuppressFlow();
            ReleasePipeline();
            FreeSlots.Push(_slot);
        }
        finally
        {
            // The clients belong to this exporter. Their pooled handlers remain shared.
            _ownedIdentity?.Dispose();
            _ownedIngestion?.Dispose();
        }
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
