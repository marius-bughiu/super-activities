using System.Globalization;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Cli.Access;

internal static class AccessCommand
{
    private const int DefaultDays = 90, MaxDays = 3660, ShownProcesses = 20;

    private const string Usage = """
        super access usage-report <file or folder>... --output <new folder> [options]
            [--grants <file>] [--mapping <file>] [--days <1..3660, default 90>] [--as-of <date or time in UTC>]
        super access grants <deployment> <authentication> --output <new file>

        usage-report adds up security events of Super. It lists the systems of each process and, with
        --grants, the access of each robot account that no event used. It reads JSON Lines, results of
        Log Analytics as CSV or JSON and exports of Splunk as CSV or JSON.
        grants reads folders, accounts, roles and the names of assets from Orchestrator. It changes nothing.
        See super jobs --help for the deployment and the authentication.
        Exit codes: 0 no findings, 1 findings, 2 invalid input or failure, 3 incomplete.
        """;

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token,
        TimeProvider? time = null, Func<OrchestratorDeployment, string?, OrchestratorClient>? connect = null)
    {
        if (args is ["access", "--help" or "-h"] or ["access", _, "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        var now = (time ?? TimeProvider.System).GetUtcNow();
        Func<Task<int>> run;
        try
        {
            run = args switch
            {
                ["access", "usage-report", ..] => Report(args, now, output, token),
                ["access", "grants", ..] => Collect(args, now, output, connect ?? Connect, token),
                _ => throw new ArgumentException()
            };
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            return await run();
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Only these types carry text of this tool. Others may contain an address, a path or a part of the input.
            error.WriteLine(ex switch
            {
                OperationCanceledException => "Cancelled.",
                InvalidDataException or OrchestratorException => ex.Message,
                _ => "The command failed. Check the input files, the credentials, the outbound HTTP settings and the output path. Use a new output path."
            });
            return 2;
        }
    }

    private static Func<Task<int>> Report(string[] args, DateTimeOffset now, TextWriter output, CancellationToken token)
    {
        int first = Array.FindIndex(args, 2, value => value.StartsWith('-'));
        if (first < 0) first = args.Length;
        var paths = args[2..first].Select(Path.GetFullPath).ToArray();
        var options = JobsCommand.Options(args, first);
        string target = Take("--output") is { } folder ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) : throw new ArgumentException();
        string? grantsFile = Take("--grants"), mappingFile = Take("--mapping");
        int days = DefaultDays;
        if (Take("--days") is { } number && (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out days) || days is < 1 or > MaxDays))
            throw new ArgumentException();
        var window = new Window(Take("--as-of") is { } end ? AsOf(end) : now.UtcDateTime, days);
        if (paths.Length == 0 || options.Count != 0) throw new ArgumentException();

        return async () =>
        {
            // Fail before reading several gigabytes.
            if (Path.Exists(target)) throw new InvalidDataException("The output folder exists. Choose a new one.");
            var mapping = mappingFile == null ? new Mapping() : await Mapping.LoadAsync(mappingFile, token);
            var grants = grantsFile == null ? null : await Grants.LoadAsync(grantsFile, token);
            var log = new UsageLog(window, mapping.AccountOf(grants));
            var reader = new EventReader(mapping.Columns);
            foreach (string path in paths.SelectMany(EventReader.Expand).Distinct(StringComparer.Ordinal))
            {
                try
                {
                    await foreach (var (when, record) in reader.ReadAsync(path, token)) log.Add(when, record);
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"{Printable.Clean(Path.GetFileName(path))}: {ex.Message}");
                }
            }
            if (log.Events.Count == 0)
                throw new InvalidDataException(FormattableString.Invariant(
                    $"No event lies between {window.Start:yyyy-MM-dd HH:mm} and {window.End:yyyy-MM-dd HH:mm} UTC. {log.OutsideWindow} events lie outside, {reader.Unreadable} lines or rows were not readable, and {reader.PartialFiles} files can lack results."));

            var report = new AccessReport(log, reader.Unreadable, reader.PartialFiles, grants, grants == null ? null : new(log, grants));
            await SaveAsync(target, ReportWriter.Files(report), token);
            Print(report, output);
            return report.ExitCode;
        };

        string? Take(string key) => options.Remove(key, out var value) ? value : null;
    }

    // A date includes the whole day, so the window ends at the next midnight.
    private static DateTime AsOf(string text)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date < DateOnly.MaxValue && date.Year > 100)
            return date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        return EventRecord.ZonedTime().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) && time.Year > 100
            ? time.UtcDateTime : throw new ArgumentException();
    }

    private static Func<Task<int>> Collect(string[] args, DateTimeOffset now, TextWriter output,
        Func<OrchestratorDeployment, string?, OrchestratorClient> connect, CancellationToken token)
    {
        var options = JobsCommand.Options(args, 2);
        var (deployment, scope) = JobsCommand.Connection(options);
        string target = options.Remove("--output", out var file) ? Path.GetFullPath(file) : throw new ArgumentException();
        if (options.Count != 0) throw new ArgumentException();
        return async () =>
        {
            if (Path.Exists(target)) throw new InvalidDataException("The output file exists. Choose a new one.");
            using var client = connect(deployment, scope);
            var grants = await Grants.CollectAsync(client, now, token);
            await ReportFile.SaveAsync(target, grants.ToJson(), token);
            int unread = grants.Folders.Count(folder => folder.Unread.Count != 0);
            output.WriteLine($"Read {grants.Folders.Count} folders.");
            if (unread > 0) output.WriteLine($"Warning: {unread} folders could not be read completely. The file names the missing lists.");
            return unread == 0 ? 0 : 3;
        };
    }

    private static OrchestratorClient Connect(OrchestratorDeployment deployment, string? scope) =>
        JobsCommand.Bind(deployment, scope, new JobsEnvironment(Environment.GetEnvironmentVariable));

    // The folder appears with all files or not at all.
    private static async Task SaveAsync(string target, IEnumerable<(string Name, byte[] Content)> files, CancellationToken token)
    {
        string parent = Path.GetDirectoryName(target) ?? throw new InvalidDataException("Choose a new folder for the output.");
        Directory.CreateDirectory(parent);
        string temporary = Path.Combine(parent, $".super-{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            foreach (var (name, content) in files) await File.WriteAllBytesAsync(Path.Combine(temporary, name), content, token);
            Directory.Move(temporary, target);
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }

    private static void Print(AccessReport report, TextWriter output)
    {
        var log = report.Log;
        output.WriteLine(FormattableString.Invariant(
            $"Window {log.Window.Start:yyyy-MM-dd HH:mm} to {log.Window.End:yyyy-MM-dd HH:mm} UTC, {log.Window.Days} days. {log.Events.Count} events of {log.Processes.Count} processes."));
        foreach (var (name, process) in log.Processes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Take(ShownProcesses))
            output.WriteLine($"  {(name.Length == 0 ? "(no name)" : report.Show(name))}: {process.Events.Count} events, {log.Window.Days - process.Days.Count} of {log.Window.Days} days without events");
        if (log.Processes.Count > ShownProcesses) output.WriteLine($"  and {log.Processes.Count - ShownProcesses} more in report.json");
        foreach (string warning in report.Warnings()) output.WriteLine("Warning: " + warning);
        if (report.Review == null) output.WriteLine("No grants were given, so the report does not judge any access.");
        else
            foreach (var group in report.Review.Entitlements.GroupBy(item => item.Status).OrderBy(group => group.Key, StringComparer.Ordinal))
                output.WriteLine($"{group.Key}: {group.Count()}");
    }
}
