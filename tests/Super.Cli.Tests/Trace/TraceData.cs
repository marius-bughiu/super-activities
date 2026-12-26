using System.Text.Json;
using Super.Cli.Trace;
using Xunit;

namespace Super.Cli.Tests.Trace;

internal static class TraceData
{
    internal const string Job = "813bc423-dc95-4196-9094-f0dca4d57a4e";
    internal static readonly Guid JobKey = Guid.Parse(Job);
    internal static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);
    internal const string Throw = "System.Activities.Statements.Throw";

    internal static string Folder => Path.Combine(AppContext.BaseDirectory, "Data", "trace");
    internal static string Project => Path.Combine(Folder, "project");
    internal static string Snapshots => Path.Combine(Folder, "snapshots");

    internal static TraceSettings Settings(CommandOptions options, IReadOnlyDictionary<string, string>? environment = null) =>
        new(options, name => environment?.GetValueOrDefault(name), () => new HttpClient());

    internal static async Task<(int Code, string Output, string Error)> RunAsync(string[] args, Func<CommandOptions, TraceSettings>? settings = null, CancellationToken token = default)
    {
        using StringWriter output = new(), error = new();
        int code = await TraceCommand.RunAsync(["trace", .. args], output, error, token, settings ?? (options => Settings(options)));
        return (code, output.ToString(), error.ToString());
    }

    internal static async Task<(int Code, JsonElement Report)> JsonAsync(string[] args, Func<CommandOptions, TraceSettings>? settings = null)
    {
        var (code, output, error) = await RunAsync([.. args, "--json"], settings);
        Assert.Empty(error);
        using var document = JsonDocument.Parse(output);
        return (code, document.RootElement.Clone());
    }

    /// <summary>The trace of the failing job as OpenTelemetry JSON. Tempo and Jaeger wrap it differently.</summary>
    internal static object[] ResourceSpans(string job = Job, bool faults = true, string? trace = null) =>
    [
        new
        {
            resource = new { attributes = Attributes(("service.name", "InvoiceRobot"), ("service.version", "1.4.0"), (Names.JobKey, job)) },
            scopeSpans = new[]
            {
                new
                {
                    spans = InTrace(trace ?? Trace, new object[]
                    {
                        Span("a1", "", "InvoiceRobot", 0, 5520, true, null, (Names.WorkflowInstance, "0f8fad5b-d9cb-469f-a165-70867728950e"),
                            (Names.WorkflowFile, "Main.xaml"), (Names.RunOutcome, "Faulted"), (Names.RunExecuted, 4L)),
                        Span("a2", "a1", "Process invoices", 0, 5520, true, null, Activity("System.Activities.Statements.Sequence", "Faulted")),
                        Span("a3", "a2", "Delay", 10, 2000, false, null, Activity("System.Activities.Statements.Delay", "Closed")),
                        Span("a4", "a2", "Check invoice total", 2020, 3480, true, faults ? "The total does not match." : null,
                            [.. Activity(Throw, "Faulted"), (Names.FaultKind, "Unhandled"), (Names.FaultHandled, false), (Names.Argument + "in_ApiPassword", "synthetic-password-2")])
                    })
                }
            }
        },
        new
        {
            resource = new { attributes = Attributes(("service.name", "Caller")) },
            scopeSpans = new[] { new { spans = new[] { Span("b1", "", "Another service", 0, 9000, false, null) } } }
        }
    ];

    internal static readonly string Trace = JobKey.ToString("N");

    /// <summary>A trace with only these spans in one resource of the job.</summary>
    internal static object[] Resource(params object[] spans) =>
        [new { resource = new { attributes = Attributes(("service.name", "InvoiceRobot"), (Names.JobKey, Job)) }, scopeSpans = new[] { new { spans } } }];

    /// <summary>The same spans in this trace.</summary>
    internal static object[] InTrace(string trace, params object[] spans) => spans.Select(span =>
    {
        var copy = JsonSerializer.SerializeToNode(span)!.AsObject();
        copy["traceId"] = trace;
        return (object)copy;
    }).ToArray();

    /// <summary>A part of a workflow run.</summary>
    internal static object JobSpan(string id, string instance, int start, int duration, string? outcome, string parent = "", bool failed = false) =>
        Span(id, parent, "InvoiceRobot", start, duration, failed || outcome is "Faulted" or "Terminated" or "Aborted", null,
            [(Names.WorkflowInstance, instance), .. outcome == null ? Array.Empty<(string, object)>() : [(Names.RunOutcome, outcome)]]);

    private static (string, object)[] Activity(string type, string state) => [(Names.ActivityClrType, type), (Names.ActivityState, state)];

    internal static object Span(string id, string parent, string name, int start, int duration, bool failed, string? message, params (string, object)[] attributes)
    {
        long begin = Start.ToUnixTimeMilliseconds() * 1_000_000 + start * 1_000_000L;
        return new
        {
            spanId = id, parentSpanId = parent, name, startTimeUnixNano = begin.ToString(), endTimeUnixNano = (begin + duration * 1_000_000L).ToString(),
            attributes = Attributes(attributes), status = failed ? new { code = "STATUS_CODE_ERROR" } : (object)new { },
            events = message == null ? [] : new[]
            {
                new
                {
                    name = "exception", timeUnixNano = (begin + duration * 1_000_000L).ToString(),
                    attributes = Attributes(("exception.type", "System.InvalidOperationException"), ("exception.message", message))
                }
            }
        };
    }

    private static object[] Attributes(params (string Key, object Value)[] items) => items.Select(item => (object)new
    {
        key = item.Key,
        value = item.Value switch { bool flag => new { boolValue = flag }, long number => new { intValue = number.ToString() }, var text => (object)new { stringValue = text } }
    }).ToArray();
}
