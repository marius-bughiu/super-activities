using System.ComponentModel;
using System.Text.Json;
using NuGet.Common;
using NuGet.Configuration;
using Super.Cli.Dependencies;
using Super.Cli.Review;
using Super.Cli.Sarif;
using Super.Extensions;

namespace Super.Cli.AgentDocs;

// Diff: Package ID, old version and new version, or null for a report
internal sealed record AgentDocsCommand(string? Target, string? Feed, string[]? Diff, string? Packages, string? PolicyFile, string? Runtime,
    string? Repository, string? Json, string? Sarif, bool ShowText)
{
    internal const string Usage = """
        super deps agent-docs <folder|project.json|.nupkg> [--packages <folder>] [options]
        super deps agent-docs --feed <folder> [options]
            [--policy <file>] [--rid <runtime identifier>] [--repository <root>]
            [--json <new file>] [--sarif <new file>] [--show-text]
        super deps agent-docs --diff <package ID> <old version> <new version> [--packages <folder>] [--json <new file>]

        List and check the documentation that packages give to coding agents, and the skills in the project.
        --diff shows what changed between two versions of a package. Nothing here uses the network or runs a file.
        Packages come from the NuGet cache of this user, or from --packages.
        --show-text and --diff quote text of packages for a person. Do not give that output to an agent.
        Exit codes: 0 no findings, 1 findings, 2 invalid input or failure, 3 incomplete. With --diff, 1 means a change.
        """;

    internal static AgentDocsCommand Parse(string[] args)
    {
        string[] flags = ["--diff", "--show-text"];
        if (flags.Any(flag => args.Count(arg => arg == flag) > 1)) throw new ArgumentException();
        bool diff = args.Contains("--diff"), text = args.Contains("--show-text");
        var (operands, values) = DiffCommand.Arguments([.. args.Skip(1).Where(arg => !flags.Contains(arg))],
            diff ? ["--packages", "--json"] : ["--feed", "--packages", "--policy", "--rid", "--repository", "--json", "--sarif"]);
        string? feed = FileOption("--feed");
        if (diff ? text || operands.Count != 3 : operands.Count + (feed == null ? 0 : 1) != 1 || feed != null && values.ContainsKey("--repository")) throw new ArgumentException();
        return new(diff || feed != null ? null : Path.GetFullPath(operands[0]), feed, diff ? [.. operands] : null, FileOption("--packages"), FileOption("--policy"),
            values.GetValueOrDefault("--rid"), FileOption("--repository"), FileOption("--json"), FileOption("--sarif"), text);

        string? FileOption(string key) => values.TryGetValue(key, out string? value) ? Path.GetFullPath(value) : null;
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token, TimeProvider? time = null)
    {
        if (args is [_, _, "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        AgentDocsCommand options;
        try { options = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (options.Diff is [var id, var before, var after])
            {
                var diff = AgentDocsDiff.Compare(options.Packages ?? Cache(Environment.CurrentDirectory), id, before, after, token);
                if (options.Json != null) await ReportFile.SaveAsync(options.Json, diff.ToJson(), token);
                diff.Write(output);
                return diff.ExitCode;
            }
            var workspace = Directory.CreateTempSubdirectory("super-agent-docs-");
            try { return await options.CheckAsync(workspace.FullName, output, DateOnly.FromDateTime((time ?? TimeProvider.System).GetUtcNow().UtcDateTime), token); }
            finally { workspace.Delete(recursive: true); }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Only this type carries text of this tool. Others may contain a path or a part of a file.
            error.WriteLine(ex switch
            {
                OperationCanceledException => "Cancelled.",
                InvalidDataException => AgentDocsWriter.Message(ex.Message),
                JsonException => "Cannot read the project or the restored dependency graph.",
                Win32Exception => "The dotnet command and a .NET SDK are required.",
                _ => "The check failed. Check the input and the output paths. Use new output files."
            });
            return 2;
        }
    }

    private async Task<int> CheckAsync(string workspace, TextWriter output, DateOnly today, CancellationToken token)
    {
        var policy = Policy.Load(PolicyFile);
        var check = new ContentCheck(policy.AgentDocs, (source, file, hash) => policy.Accepts("not-checked", source, today, file, hash) != null, token);
        string name, root = "Root of the package feed";
        (string, string)? manifest = null;
        PackageSet set;
        if (Target != null)
        {
            var map = Target.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) ? null : new SourceMap(Target, Repository);
            string file = map?.ManifestFile ?? Target, folder = Path.GetDirectoryName(file)!;
            set = new(workspace, new(null, Packages ?? Cache(folder), null, Runtime));
            try { name = await set.AddProjectAsync(Target, Path.GetFileName(file), token); }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(ex.Message + " This command only reads the NuGet cache or the folder of --packages. Restore the project first.");
            }
            if (map != null)
            {
                manifest = (SourceFile.Read(file).Text, map.Manifest);
                root = "Repository root";
                foreach (var (source, content, deep) in AgentSource.Skills(folder, Repository ?? folder, (path, reason) => check.Gap(path, reason)))
                    foreach (var item in AgentSource.ReadFolder(content, deep, reason => check.Gap(source.Name, reason), check.Budget))
                        check.Add(source, item);
            }
        }
        else
        {
            set = new(workspace, new(null, Packages ?? Feed, null, Runtime));
            await set.AddFolderAsync(Feed!, token);
            name = "feed " + Path.GetFileName(Path.TrimEndingDirectorySeparator(Feed!));
        }
        foreach (var package in set.Packages.Where(package => !package.Package.Unreadable).OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase).ThenBy(package => package.Number))
        {
            var source = new AgentSource(package.Id, package.Version, AgentSource.Studio + package.Id) { Package = package };
            foreach (var item in AgentSource.ReadPackage(package.Package.ArchiveFile!, reason => check.Gap(source.Label, reason), check.Budget)) check.Add(source, item);
        }

        var findings = check.Findings.Select(finding => finding with
        {
            Accepted = policy.Accepts(finding.Rule.Id, finding.File.Source.Name, today, finding.File.Path, finding.File.Sha256)
        }).OrderByDescending(finding => finding.Severity).ThenBy(finding => finding.File.Source.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(finding => finding.File.Path, StringComparer.Ordinal).ThenBy(finding => finding.Line).ThenBy(finding => finding.Rule.Id, StringComparer.Ordinal).ToArray();
        // What an assembly can do is a question for super deps audit.
        var gaps = check.Gaps.Concat(set.Gaps.Where(gap => gap.Check != "capabilities")).Distinct()
            .OrderBy(gap => gap.Reason, StringComparer.Ordinal).ThenBy(gap => gap.Subject, StringComparer.OrdinalIgnoreCase).ToArray();
        var report = new AgentDocsReport(name, root, policy.FailOn, set.Packages.Count, check.Files,
            findings.Where(finding => finding.Accepted == null).ToArray(), findings.Where(finding => finding.Accepted != null).ToArray(), gaps);
        if (Json != null) await ReportFile.SaveAsync(Json, AgentDocsWriter.ToJson(report), token);
        if (Sarif != null) await ReportFile.SaveAsync(Sarif, AgentDocsWriter.ToSarif(report, manifest), token);
        AgentDocsWriter.Table(report, ShowText, output);
        return report.ExitCode;
    }

    // The folder that NuGet and Studio unpack packages into, unless a setting or NUGET_PACKAGES names another one.
    private static string Cache(string folder)
    {
        try { return SettingsUtility.GetGlobalPackagesFolder(Settings.LoadDefaultSettings(folder)); }
        catch (NuGetConfigurationException) { throw new InvalidDataException("Cannot read the NuGet configuration. Name the package folder with --packages."); }
    }
}
