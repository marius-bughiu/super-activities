using System.Activities;
using System.Activities.Tracking;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Guardrails.Activities;

internal static class GuardrailRecord
{
    internal const string Kind = TelemetrySchema.Prefix + "ai.guardrail";

    // All strings except the data being hashed are fixed codes supplied here or
    // by built-in rules. A plug-in returns a number only. Never serialize text,
    // a display name, an exception or an external classifier's explanation.
    internal static void Emit(CodeActivityContext context, string operation, string input, string verdict,
        string[] rules, double? score = null, string? output = null)
    {
        try
        {
            if (SuperExtensions.SettingsForRun(context) is RunConfiguration { Disabled: true } or
                RunConfiguration { Failed: true }) return;
            var time = DateTime.UtcNow;
            var id = context.WorkflowInstanceId;
            var json = JsonSerializer.Serialize(new
            {
                type = Kind, schemaVersion = "1.0.0", eventTime = time, workflowInstanceId = id,
                data = new
                {
                    operation, verdict, score, rules, inputLength = input.Length, inputSha256 = Hash(input),
                    outputLength = output?.Length, outputSha256 = output == null ? null : Hash(output)
                }
            });
            var dispatcher = SuperExtensions.TryDispatcherFor(context);
            if (dispatcher == null)
            {
                var record = new CustomTrackingRecord(Kind);
                record.Data.Add("Record", json);
                context.Track(record);
                return;
            }

            var run = dispatcher.ContextFor(id);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Record"] = dispatcher.Policy.Redaction.PrepareRecord(json),
                [TelemetryConventions.WorkflowInstanceId] = id.ToString("D"),
                [TelemetryConventions.TraceId] = run.TraceId
            };
            if (run.JobId is { } job) fields[TelemetryConventions.JobKey] = job.ToString("D");
            dispatcher.PublishRecord(new SinkEvent(Kind, fields, time));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Diagnostics cannot turn a blocked decision into an allowed one.
            SuperExtensions.LogDiagnostic(context, "SUPER-D014", "Could not report a guardrail decision.",
                System.Diagnostics.TraceEventType.Warning);
        }
    }

    private static string Hash(string text)
    {
        // A length violation can involve a very large input. Bound the scratch
        // space while preserving surrogate pairs split across successive chunks.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes = stackalloc byte[2048];
        var encoder = Encoding.UTF8.GetEncoder();
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            encoder.Convert(remaining, bytes, flush: true, out int used, out int written, out _);
            hash.AppendData(bytes[..written]);
            remaining = remaining[used..];
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
