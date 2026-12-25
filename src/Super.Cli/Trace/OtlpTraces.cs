using System.Globalization;
using System.Net;
using System.Text.Json;
using Super.Cli.Dependencies;

namespace Super.Cli.Trace;

/// <summary>
/// The spans of a job from Grafana Tempo or Jaeger. Both return OpenTelemetry JSON. Usually the trace ID is the job key.
/// A job that continues the trace of its caller has another one, which a search for the attribute finds.
/// </summary>
internal sealed class OtlpTraces(bool jaeger, Uri server, int days, string? service, ServerCredential? credential, HttpClient client, TimeProvider time) : ITraceBackend
{
    /// <summary>A job has one trace. More than one needs a run without a stable trace ID, such as a second unconnected workflow.</summary>
    private const int MaxTraces = 10;
    private readonly WebReader _web = new(client);

    public async Task<JobTrace> ReadAsync(Guid job, CancellationToken token)
    {
        string own = job.ToString("N");
        var found = new Collector(job);
        using (var trace = await TraceAsync(own, token)) found.Add(trace);
        if (!found.Any)
        {
            if (jaeger)
            {
                try
                {
                    using var traces = await _web.JsonAsync(new(server, "api/v3/traces?" + Search(job)), credential, token);
                    found.Add(traces);
                }
                // Before 2.19 the search had other names for its parameters and no attributes. A storage can also refuse a search without a service.
                catch (UnavailableException error) when (error.Status is HttpStatusCode.BadRequest or HttpStatusCode.NotImplemented) { found.NotSearched(); }
            }
            else
            {
                using var search = await _web.JsonAsync(new(server, "api/search?" + Search(job)), credential, token);
                // Tempo leaves out leading zeros here. Take only what can be an ID.
                var ids = (search?.RootElement ?? default).Items("traces").Select(item => (item.Text("traceID") ?? "").PadLeft(32, '0'))
                    .Where(id => id != own && id.Length == 32 && id.All(char.IsAsciiHexDigit)).Distinct().ToArray();
                foreach (string id in ids)
                    using (var trace = await TraceAsync(id, token)) found.Add(trace);
                if (ids.Length >= MaxTraces) found.Limited();
            }
        }
        return found.Result();
    }

    private Task<JsonDocument?> TraceAsync(string id, CancellationToken token) =>
        _web.JsonAsync(new(server, jaeger ? $"api/v3/traces/{id}" : $"api/v2/traces/{id}?span_pruning=false"), credential, token);

    private string Search(Guid job)
    {
        var end = time.GetUtcNow();
        var start = end.AddDays(-days);
        static string Rfc(DateTimeOffset value) => Uri.EscapeDataString(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        if (!jaeger)
            return $"q={Uri.EscapeDataString($"{{ resource.{Names.JobKey} = \"{job:D}\" }}")}&limit={MaxTraces}&spss=1" +
                $"&start={start.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}&end={end.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        string attributes = JsonSerializer.Serialize(new Dictionary<string, string> { [Names.JobKey] = job.ToString("D") });
        return $"query.attributes={Uri.EscapeDataString(attributes)}&query.startTimeMin={Rfc(start)}&query.startTimeMax={Rfc(end)}&query.searchDepth={MaxTraces}" +
            (service == null ? "" : "&query.serviceName=" + Uri.EscapeDataString(service));
    }

    /// <summary>Takes the spans of one job out of OpenTelemetry JSON. A trace can also hold spans of callers and other jobs.</summary>
    internal sealed class Collector(Guid job)
    {
        private readonly Dictionary<string, TraceSpan> _spans = new(StringComparer.Ordinal);
        private readonly List<TraceFault> _faults = [];
        private readonly HashSet<string> _notes = [];

        internal bool Any => _spans.Count != 0;

        internal void NotSearched() => _notes.Add("The server has no trace with the ID of the job and rejected the search for the job key. " +
            "The search needs Jaeger 2.19 or later, and some storages need --service. A job that continued the trace of its caller cannot be found here.");

        internal void Limited() => _notes.Add($"The search returned its limit of {MaxTraces} traces. The job can have more.");

        internal void Add(JsonDocument? answer)
        {
            var root = answer?.RootElement ?? default;
            // Tempo wraps the trace in "trace" and Jaeger in "result".
            var body = root.Get("trace").ValueKind == JsonValueKind.Object ? root.Get("trace") : root.Get("result");
            // The enumeration can come as its name or its number.
            if (root.Text("status") is "PARTIAL" or "1") _notes.Add("The server returned a part of the trace only.");
            foreach (var resource in body.Items("resourceSpans"))
            {
                var shared = Attributes(resource.Get("resource"));
                if (!Guid.TryParse(shared.GetValueOrDefault(Names.JobKey), out var key) || key != job) continue;
                foreach (var scope in resource.Items("scopeSpans"))
                    foreach (var span in scope.Items("spans")) Add(span, shared);
            }
        }

        private void Add(JsonElement span, Dictionary<string, string> shared)
        {
            var attributes = Attributes(span);
            bool isJob = attributes.ContainsKey(Names.WorkflowInstance);
            string id = span.Text("spanId") ?? "";
            DateTimeOffset? start = Time(span.Text("startTimeUnixNano")), end = Time(span.Text("endTimeUnixNano"));
            foreach (string name in new[] { Names.ServiceName, Names.ServiceVersion })
                if (isJob && shared.TryGetValue(name, out string? value)) attributes[name] = value;
            string title = span.Text("name") ?? "";
            var record = new TraceSpan(id, span.Text("parentSpanId") is { Length: > 0 } parent ? parent : null, title, start,
                (end - start)?.TotalMilliseconds, span.Get("status").Text("code") is "2" or "STATUS_CODE_ERROR", attributes) { IsJob = isJob };
            // Stores can return a span twice while they copy it from memory to disk.
            if (!_spans.TryAdd(id, record)) return;
            foreach (var item in span.Items("events").Where(item => item.Text("name") == "exception"))
            {
                var details = Attributes(item);
                _faults.Add(new(Time(item.Text("timeUnixNano")), id, details.GetValueOrDefault(Names.ExceptionType), details.GetValueOrDefault(Names.ExceptionMessage),
                    Names.Flag(attributes, Names.FaultHandled), details.GetValueOrDefault(Names.FaultKind) ?? attributes.GetValueOrDefault(Names.FaultKind))
                {
                    Activity = title, ActivityType = record.Type, Values = Names.Arguments(attributes)
                });
            }
        }

        internal JobTrace Result()
        {
            string? file = _spans.Values.Select(span => span.Attributes.GetValueOrDefault(Names.WorkflowFile)).Where(name => name != null).Distinct().ToArray() is [var only] ? only : null;
            return new(_spans.Values.ToArray(), _faults.Select(fault => fault with { WorkflowFile = file }).ToArray(), _notes.Count == 0, _notes.ToArray());
        }

        private static DateTimeOffset? Time(string? nanoseconds) =>
            long.TryParse(nanoseconds, NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value > 0
                ? DateTimeOffset.UnixEpoch.AddTicks(value / 100) : null;

        private static Dictionary<string, string> Attributes(JsonElement owner)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in owner.Items("attributes"))
            {
                var value = item.Get("value");
                if (item.Text("key") is { } key && (value.Text("stringValue") ?? value.Text("intValue") ?? value.Text("doubleValue") ?? value.Text("boolValue")) is { } text)
                    result[key] = text;
            }
            return result;
        }
    }
}
