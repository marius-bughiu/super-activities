using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Super.Cli.Sarif;
using Super.Shared;

namespace Super.Cli.Scan;

/// <summary>Results of uip rpa analyze: from files that exist, or from running the program for a private copy of each project.</summary>
// folder: Has <ID of the process>.json for each result
// program: The uip that the user named
internal sealed partial class AnalysisSource(string? folder, string? program, string workspace)
{
    private const int MaxOutput = 32 * 1024 * 1024;
    private readonly ConcurrentDictionary<string, bool> _used = new(StringComparer.OrdinalIgnoreCase);
    // Several restores at once would compete for the same package cache.
    private readonly SemaphoreSlim _turn = new(1);
    private Fact<string>? _version;
    private int _runs;

    internal async Task AddAsync(ProcessReport report, ProcessFiles files, CancellationToken token)
    {
        // Windows allows no colon in the name of a file, and the ID of a process with a hidden name has one.
        if (folder != null && OperatingSystem.IsWindows() && report.Id.Contains(':')) return;
        string? file = folder == null ? null : Path.GetFullPath(Path.Combine(folder, report.Id + ".json"));
        try
        {
            if (file != null)
            {
                // A link can lead to a file outside the folder.
                for (string path = file, root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder!)); path.Length > root.Length; path = Path.GetDirectoryName(path)!)
                    SourceFile.RequireOrdinaryPath(path);
                // File.Exists is also false in a folder without permission.
                await using var stream = File.OpenRead(file);
                _used[file] = true;
                if (stream.Length > MaxOutput) throw new InvalidDataException();
                using var reader = new StreamReader(stream);
                // The report names neither the version of uip nor the policy.
                report.Analysis = Result(await reader.ReadToEndAsync(token), Fact.Unknown<string>(), files);
            }
            else if (program != null && !report.IsPackage && files.Paths.Contains(ProcessFiles.Manifest))
            {
                await _turn.WaitAsync(token);
                try { report.Analysis = await RunAsync(report, files, token); }
                finally { _turn.Release(); }
            }
        }
        catch (Exception ex) when (file != null && ex is FileNotFoundException or DirectoryNotFoundException or PathTooLongException) { } // No report, no result.
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (file != null) _used[file] = true;
            report.Analysis = Fact.Unknown<AnalysisResult>();
            report.Problems.Add(new("", file != null ? "The analyzer report cannot be read." : "uip rpa analyze gave no result. Run it for this project to see why."));
        }
    }

    /// <summary>Reports in the folder that belong to no process, and folders that cannot be read. A wrong path would otherwise look like a missing analysis.</summary>
    internal IReadOnlyList<Problem> Unused(CancellationToken token)
    {
        if (folder == null) return [];
        var problems = new List<Problem>();
        foreach (string file in ScanInputs.Files(folder, ".json", closed => Add(closed, "The folder with analyzer reports cannot be read."), token))
            if (!_used.ContainsKey(Path.GetFullPath(file))) Add(file, "No process has the ID of this analyzer report.");
        return problems.OrderBy(problem => problem.Subject, StringComparer.Ordinal).ToArray();

        void Add(string path, string reason) =>
            problems.Add(new(path == folder ? "" : ScanText.Path(DiskPaths.Relative(folder, path)), reason));
    }

    private static AnalysisResult Result(string json, Fact<string> version, ProcessFiles files)
    {
        var report = AnalyzerReport.Parse(json);
        // The descriptions can quote a value, so only the rule and the file stay.
        var findings = report.Findings
            .GroupBy(finding => (finding.RuleId, finding.RuleName, finding.Level, File: FileOf(finding.FilePath, files)))
            .Select(group => new AnalysisFinding(ScanText.Clean(group.Key.RuleId), ScanText.Clean(group.Key.RuleName), group.Key.Level, ScanText.Path(group.Key.File), group.Count()))
            .OrderBy(finding => finding.Rule, StringComparer.Ordinal).ThenBy(finding => finding.File, StringComparer.Ordinal)
            .ThenBy(finding => finding.Name, StringComparer.Ordinal).ThenBy(finding => finding.Level, StringComparer.Ordinal).ToArray();
        return new(report.Source, version, Fact.Unknown<string>(), findings);
    }

    // The report has the full path on the machine that wrote it. Some rules name only the folder.
    private static string FileOf(string path, ProcessFiles files)
    {
        path = "/" + path;
        for (int slash = 0; slash >= 0; slash = path.AsSpan(slash + 1).IndexOfAny('/', '\\') is >= 0 and var next ? slash + 1 + next : -1)
        {
            string file = path[(slash + 1)..], normal = file.Replace('\\', '/');
            // A backslash is a part of the name on Linux and macOS, or it separates the folders in a report of Windows.
            if (files.Paths.Contains(file)) return file;
            if (files.Paths.Contains(normal)) return normal;
        }
        return "";
    }

    private async Task<AnalysisResult> RunAsync(ProcessReport report, ProcessFiles files, CancellationToken token)
    {
        // uip restores packages and writes into the project folder. The scanned files stay as they are.
        string run = Path.Combine(workspace, $"analysis-{_runs++}"), copy = Directory.CreateDirectory(Path.Combine(run, "project")).FullName;
        try
        {
            foreach (string path in files.Paths)
            {
                if (!ProcessFiles.IsOrdinary(path) || await files.ReadAsync(path, SourceFile.MaxBytes, token) is not { } content)
                {
                    report.Problems.Add(new(ScanText.Path(path), "The analysis ran without this file, because of its size or name."));
                    continue;
                }
                string target = Path.Combine(copy, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, content, token);
            }
            _version ??= Version().Match(await StartAsync(["--version"], copy, token)) is { Success: true } match ? match.Value : Fact.Unknown<string>();
            return Result(await StartAsync(["rpa", "analyze", copy, "--log-level", "info", "--output", "json"], copy, token), _version.Value, files);
        }
        finally { ScanInputs.Delete(run); }
    }

    // The exit code says nothing more than the output, which is checked.
    private async Task<string> StartAsync(string[] args, string directory, CancellationToken token)
    {
        var start = new ProcessStartInfo(program!, args)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["UIPATH_CLI_DISABLE_VERSION_SYNC"] = "1";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        using var uip = Process.Start(start) ?? throw new Win32Exception();
        try
        {
            uip.StandardInput.Close();
            var errors = uip.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token);
            var output = new StringBuilder();
            var buffer = new char[65536];
            for (int read; (read = await uip.StandardOutput.ReadAsync(buffer, limit.Token)) > 0; output.Append(buffer, 0, read))
                if (output.Length > MaxOutput) throw new InvalidDataException();
            await Task.WhenAll(errors, uip.WaitForExitAsync(limit.Token));
            return output.ToString();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new InvalidDataException(); }
        finally { if (!uip.HasExited) GitRepository.Stop(uip); }
    }

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+[0-9A-Za-z.+-]{0,60}(?=\s*\z)", RegexOptions.CultureInvariant)]
    private static partial Regex Version();
}
