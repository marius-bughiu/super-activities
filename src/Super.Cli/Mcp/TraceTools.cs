using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Super.Cli.Trace;

namespace Super.Cli.Mcp;

internal static class TraceTools
{
    private const string Key = "The key of the job in Orchestrator, a GUID.";

    internal static IEnumerable<McpServerTool> Create(TraceSettings settings)
    {
        Task<CallToolResult> Read(string view, string jobKey, int top, CancellationToken token) =>
            ToolGroup.ResultAsync(async () => (await settings.ReadAsync(view, TraceSettings.JobKey(jobKey), top, token)).ToJson());

        yield return ToolGroup.Tool("failure_context", "Failure of a UiPath job",
            "Shows why a UiPath job failed: exception, activity, workflow file, IdRef and the activities before the fault. Start here for a failed job. " +
            "location.basis says how certain the file and IdRef are.",
            ([Description(Key)] string jobKey, CancellationToken token) => Read("failure", jobKey, 10, token));
        yield return ToolGroup.Tool("get_job_trace", "Trace of a UiPath job",
            "Lists the activities of a UiPath job in order with states, durations and faults. A long job is summarized.",
            ([Description(Key)] string jobKey, CancellationToken token) => Read("get", jobKey, 10, token));
        yield return ToolGroup.Tool("slowest_activities", "Slowest activities of a UiPath job",
            "Lists the activities of a UiPath job that took the longest themselves, without the time of the activities inside them.",
            ([Description(Key)] string jobKey, [Description("How many activities, 1 to 100.")] int count = 10, CancellationToken token = default) =>
                Read("slowest", jobKey, Math.Clamp(count, 1, 100), token));
    }
}
