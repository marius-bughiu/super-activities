using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Super.Cli.Review;

namespace Super.Cli;

internal static class Program
{
    internal const string Usage = """
        super verify <project> [--json]
        super inject <project> [--version <Extensions version>] [--dry-run]
        super verify --tree <folder> [--json]
        super inject --tree <folder> [--version <version>] [--dry-run]
        super verify --repos <list> [--json]
        super inject --repos <list> [--branch <name>] [--version <version>] [--dry-run]
        super jobs --help    List jobs in one Orchestrator folder as JSON.
        super sbom --help    Inventory UiPath packages and assemblies as CycloneDX or SPDX.
        super sarif --help   Convert UiPath Workflow Analyzer JSON to SARIF 2.1.0.
        super deps --help    Audit the packages of an automation or a feed, and what they tell coding agents.
        super diff --help    Compare two versions of workflows without layout changes.
        super digest --help  Print a compact outline of a workflow or a project.
        super provenance --help  Check that files of a coding agent have a recorded review.
        super scan --help    List the projects or packages of an estate with versions, coverage and secrets.
        super guard --help   Check the uip commands of a coding agent from its hook.
        super audit --help   Verify signed audit chains and find jobs without one.
        super access --help  Compare the access of robot accounts with what their processes used.
        super policy --help  Sign, check and try out the policy that operators set for Super.
        super trace --help   Show the activities and faults of a job from your telemetry or failure snapshots.
        super mcp --help     Offer the same traces to coding agents through a read-only MCP server.

        A project is its folder or project.json. Supply --version when adding the package.
        --repos reads one local Git root per line. Only repository mode creates branches and commits.
        No command pushes commits. Only sbom, deps and scan --uip restore workflow dependencies.
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args is ["guard", ..]) return Guard.GuardCommand.Run(args, Console.OpenStandardInput(), Console.Out, Console.Error);
        if (args is not ["jobs" or "sbom" or "sarif" or "deps" or "diff" or "digest" or "audit" or "access" or "trace" or "mcp" or "provenance" or "scan", ..]) return Run(args, Console.Out, Console.Error);
        using var cancellation = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cancellation.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try
        {
            return args[0] switch
            {
                "sbom" => await Sbom.SbomCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "deps" => await Dependencies.AuditCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "diff" => await Review.DiffCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "digest" => await Review.DigestCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "access" => await Access.AccessCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "trace" => await Trace.TraceCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "mcp" => await Mcp.McpCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "provenance" => await Provenance.ProvenanceCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "scan" => await Scan.ScanCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "sarif" => await Sarif.SarifCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                "audit" => await Trail.TrailCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token),
                _ => await JobsCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token)
            };
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["policy", ..]) return Policies.PolicyCommand.Run(args, output, error, Environment.GetEnvironmentVariable);
        if (args is ["-h"] or ["--help"] or ["verify" or "inject", "--help"])
        {
            output.WriteLine(Usage);
            return 0;
        }

        try
        {
            var options = Options.Parse(args);
            var batches = Batch.Plan(options);
            var reports = batches.SelectMany(batch => batch.Projects).Select(project => project.Report).ToArray();
            if (options.Json)
                output.WriteLine(JsonSerializer.Serialize(new { projects = reports }, JsonSerializerOptions.Web));
            else
            {
                foreach (var batch in batches)
                {
                    if (options.Inject) batch.Apply(options.DryRun, output);
                    foreach (var project in batch.Projects)
                    {
                        var report = project.Report;
                        if (report.Skipped != null)
                        {
                            error.WriteLine(SafeText.Log($"Skipped {report.Skipped} project {report.Project}"));
                            continue;
                        }
                        foreach (var message in report.Manual) error.WriteLine(SafeText.Log($"{report.Project}  {message}"));
                        if (options.Inject) continue;
                        foreach (var problem in report.Findings)
                        {
                            var file = Path.Combine(report.Project, problem.File);
                            output.WriteLine(SafeText.Log($"{file}({problem.Line}) {problem.Code} IdRef={problem.IdRef ?? "(none)"}  {problem.Message}"));
                        }
                        if (report.Findings.Count == 0) output.WriteLine(SafeText.Log($"Verified {report.Files.Count} workflows in {report.Project}"));
                    }
                }
            }
            return !options.Inject && reports.Any(project => project.Findings.Count != 0) ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or Win32Exception or NotSupportedException)
        {
            string message = ex switch
            {
                InvalidDataException => ex.Message,
                FileNotFoundException missing => $"File not found: {missing.FileName}",
                JsonException parse => $"Invalid project.json near line {parse.LineNumber + 1}.",
                DecoderFallbackException => "Unsupported source encoding. Use UTF-8 or UTF-16 with a byte order mark.",
                Win32Exception => "Git is required for repository mode.",
                _ => "Cannot read or update the selected path. Check its location and permissions."
            };
            if (args.Contains("--json"))
                output.WriteLine(JsonSerializer.Serialize(new { error = message, projects = Array.Empty<ProjectReport>() }));
            else error.WriteLine(message == Usage ? message : SafeText.Log(message));
            return 2;
        }
    }
}

internal sealed record Options(bool Inject, string Target, string Path, string? Version, bool DryRun, bool Json, string Branch)
{
    internal static Options Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("inject" or "verify")) throw Invalid();
        bool inject = args[0] == "inject", json = false, dryRun = false;
        string? path = null, version = null, branch = null;
        string target = "project";
        for (int i = 1; i < args.Length; i++)
        {
            string Value()
            {
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-')) throw Invalid();
                return args[i];
            }

            switch (args[i])
            {
                case "--json" when !inject && !json: json = true; break;
                case "--dry-run" when inject && !dryRun: dryRun = true; break;
                case "--version" when inject && version == null:
                    version = Value();
                    if (!ProjectManifest.ValidVersion(version))
                        throw new InvalidDataException("Use an exact three-part Extensions version, optionally with a prerelease suffix.");
                    break;
                case "--branch" when inject && branch == null:
                    branch = Value();
                    if (branch.StartsWith("@{", StringComparison.Ordinal)) throw Invalid();
                    break;
                case "--tree" or "--repos" when path == null:
                    target = args[i];
                    path = Value();
                    break;
                default:
                    if (path != null || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-')) throw Invalid();
                    path = args[i];
                    break;
            }
        }
        if (path == null || branch != null && target != "--repos") throw Invalid();
        return new(inject, target, path, version, dryRun, json, branch ?? "codex/super-initialize");

        static InvalidDataException Invalid() => new(Program.Usage);
    }
}
