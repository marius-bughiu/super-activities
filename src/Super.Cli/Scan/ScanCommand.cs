using System.ComponentModel;
using Super.Cli.Dependencies;
using Super.Extensions;

namespace Super.Cli.Scan;

internal sealed record ScanCommand(IReadOnlyList<string> Paths, string? Repositories, string? Feed, string? ConfigFile,
    string? Analysis, string? Uip, string? Json, string? Csv, string? Sarif)
{
    internal const string Usage = """
        super scan <folder|.nupkg>... [options]
        super scan --repos <list> [options]
        super scan --feed <folder or feed name in the NuGet configuration> [--configfile <nuget.config>] [options]
            [--json <new file>] [--csv <new file>] [--sarif <new file>]
            [--analysis <folder with analyzer reports> | --uip <uip program>]

        List the UiPath projects below folders, in Git repositories or in packages, with their compatibility, .NET and Robot
        version, packages, Super coverage, hosts and hardcoded secrets. No scanned file is changed or executed.
        --repos reads one local Git root or https or ssh address per line, and scans the current commit.
        --uip runs uip rpa analyze for a private copy of each project. This restores its packages and runs their rules.
        The reports are confidential.
        Exit codes: 0 no findings, 1 findings, 2 invalid input or failure, 3 incomplete.
        """;

    internal static ScanCommand Parse(string[] args)
    {
        var paths = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            string value = args[i];
            if (value is "--repos" or "--feed" or "--configfile" or "--analysis" or "--uip" or "--json" or "--csv" or "--sarif")
            {
                if (++i == args.Length || !Value(args[i]) || !values.TryAdd(value, args[i])) throw new ArgumentException();
            }
            else if (Value(value)) paths.Add(Path.GetFullPath(value));
            else throw new ArgumentException();
        }
        string? repositories = FileOption("--repos"), feed = values.GetValueOrDefault("--feed");
        if ((paths.Count > 0 ? 1 : 0) + (repositories == null ? 0 : 1) + (feed == null ? 0 : 1) != 1
            || feed == null && values.ContainsKey("--configfile") || values.ContainsKey("--analysis") && values.ContainsKey("--uip")) throw new ArgumentException();
        return new(paths, repositories, feed, FileOption("--configfile"), FileOption("--analysis"), FileOption("--uip"),
            FileOption("--json"), FileOption("--csv"), FileOption("--sarif"));

        static bool Value(string value) => !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');
        string? FileOption(string key) => values.TryGetValue(key, out string? value) ? Path.GetFullPath(value) : null;
    }

    // connect: Creates the HTTP client for a feed on a server
    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token, Func<HttpClient>? connect = null)
    {
        if (args is ["scan", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        ScanCommand options;
        try { options = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }
        try
        {
            options.Check();
            var workspace = Directory.CreateTempSubdirectory("super-scan-");
            ScanReport report;
            try { report = await options.ScanAsync(workspace.FullName, connect ?? AuditCommand.Connect, token); }
            finally
            {
                if (!ScanInputs.Delete(workspace.FullName))
                    error.WriteLine(Printable.Clean($"The private folder {workspace.FullName} cannot be deleted. It can hold copies of your projects. Delete it."));
            }
            if (Directory.Exists(workspace.FullName))
                report = report with { Problems = [.. report.Problems, new(workspace.Name, "This private folder in the temporary folder cannot be deleted.")] };
            if (options.Json != null) await ReportFile.SaveAsync(options.Json, ScanWriter.ToJson(report), token, ownerOnly: true);
            if (options.Csv != null) await ReportFile.SaveAsync(options.Csv, ScanWriter.ToCsv(report), token, ownerOnly: true);
            if (options.Sarif != null) await ReportFile.SaveAsync(options.Sarif, ScanWriter.ToSarif(report), token, ownerOnly: true);
            ScanWriter.Summary(report, output);
            return report.ExitCode;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Only these two types carry text of this tool. Others may contain a path or a part of a file.
            error.WriteLine(ex switch
            {
                OperationCanceledException => "Scan cancelled.",
                InvalidDataException or UnavailableException => Printable.Clean(ex.Message),
                Win32Exception => options.Uip == null ? "Git is required for --repos." : "Git or the program of --uip cannot be started.",
                _ => "The scan failed. Check the input, the outbound HTTP settings and the output paths. Use new output files."
            });
            return 2;
        }
    }

    // A wrong name must not cost a long scan.
    private void Check()
    {
        foreach (string path in Paths)
            if (!Directory.Exists(path) && !(File.Exists(path) && path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Expected folders with projects and .nupkg files that exist.");
        if (Paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Paths.Count) throw new InvalidDataException("Name each input once.");
        if (Repositories != null && !File.Exists(Repositories)) throw new InvalidDataException("The list of repositories does not exist.");
        if (Analysis != null && !Directory.Exists(Analysis)) throw new InvalidDataException("The folder with analyzer reports does not exist.");
        if (Uip != null && !File.Exists(Uip)) throw new InvalidDataException("The program of --uip does not exist. Write its full path.");
        string[] outputs = [.. new[] { Json, Csv, Sarif }.OfType<string>()];
        if (outputs.Any(Path.Exists) || outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Length)
            throw new InvalidDataException("Use a new output file for each report.");
    }

    private async Task<ScanReport> ScanAsync(string workspace, Func<HttpClient> connect, CancellationToken token)
    {
        var inputs = new ScanInputs(workspace, new(Analysis, Uip, workspace));
        foreach (string path in Paths)
            if (Directory.Exists(path)) await inputs.AddFolderAsync(path, token);
            else await inputs.AddPackageAsync(path, token);
        if (Repositories != null)
            foreach (var (line, repository) in RepositoryList.Read(Repositories, ScanInputs.IsAddress)) await inputs.AddRepositoryAsync(repository, line, token);
        if (Feed != null)
        {
            if (Directory.Exists(Feed)) await inputs.AddPackagesAsync(Path.GetFullPath(Feed), token);
            else
            {
                var configuration = new NuGetConfiguration(ConfigFile, workspace);
                var source = configuration.Find(Feed) ?? throw new InvalidDataException("The feed is no folder and no enabled source in the NuGet configuration.");
                if (configuration.Folder(Feed) is { } folder) await inputs.AddPackagesAsync(folder, token);
                else
                {
                    using var client = connect();
                    await inputs.AddFeedAsync(source.Name, new NuGetFeed(new WebReader(client), source.Source, configuration.Credential(source.Source)), token);
                }
            }
        }
        return inputs.Report();
    }
}
