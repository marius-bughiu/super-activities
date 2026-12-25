using Super.Extensions;

namespace Super.Cli.Trace;

internal static class TraceCommand
{
    internal const string Usage = """
        super trace get --job-key <GUID> [options]        The activities of a job with states, durations and faults.
        super trace failure --job-key <GUID> [options]    The faults, with file, IdRef and what ran before.
        super trace slowest --job-key <GUID> [options]    The activities that took the longest. Use --top 1 to 100.

          --json                  Write JSON instead of text.
        """ + "\n" + TraceSettings.Options + """

        Exit codes: 0 no failure, 1 the job failed, 2 invalid input or failure, 3 nothing, only a part or no known end found.
        """;

    // settings: Tests replace the network and the clock.
    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token,
        Func<CommandOptions, TraceSettings>? settings = null)
    {
        if (args is ["trace", "--help" or "-h"] or ["trace", _, "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        try
        {
            if (args is not ["trace", ("get" or "failure" or "slowest") and var view, ..]) throw new ArgumentException();
            var options = new CommandOptions(args.AsSpan(2), "--json");
            bool json = options.Take("--json") != null;
            string? key = options.Take("--job-key");
            int top = view == "slowest" ? options.Number("--top", 10, 1, 100) : 10;
            var source = settings?.Invoke(options) ?? new TraceSettings(options, Environment.GetEnvironmentVariable);
            options.Done();
            var report = await source.ReadAsync(view, TraceSettings.JobKey(key), top, token);
            if (json) output.WriteLine(report.ToAscii());
            else TraceText.Write(report, output);
            return report.ExitCode;
        }
        catch (ArgumentException)
        {
            error.WriteLine(Usage);
            return 2;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            error.WriteLine(TraceSettings.Explain(ex));
            return 2;
        }
    }
}
