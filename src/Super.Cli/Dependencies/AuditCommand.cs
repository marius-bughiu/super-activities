using System.ComponentModel;
using System.Text.Json;
using Super.Cli.Sarif;
using Super.Extensions;

namespace Super.Cli.Dependencies;

internal sealed record AuditCommand(string Verb, string? Target, string? Feed, string? PolicyFile, string? ConfigFile, string? Runtime,
    string? Cache, string? Repository, string? Json, string? Sarif, string? Snapshot, string? Packages)
{
    internal const string Usage = """
        super deps audit <folder|project.json|.nupkg> [options]
        super deps audit --feed <folder or feed name in the NuGet configuration> [options]
            [--policy <file>] [--configfile <nuget.config>] [--rid <runtime identifier>] [--cache <folder>]
            [--repository <root>] [--json <new file>] [--sarif <new file>]
            [--offline <snapshot folder> --packages <local feed folder>]
        super deps snapshot <new folder> [--configfile <nuget.config>]
        super deps policy
        super deps agent-docs --help

        Check the packages of an automation, or of a feed, against a policy. No workflow or assembly is executed.
        snapshot downloads the advisories for --offline. policy prints the default policy.
        agent-docs checks the documentation and skills that packages and projects give to coding agents.
        Exit codes: 0 no findings, 1 findings, 2 invalid input or failure, 3 incomplete.
        """;

    internal static AuditCommand Parse(string[] args)
    {
        if (args is ["deps", "policy"]) return new("policy", null, null, null, null, null, null, null, null, null, null, null);
        if (args is not ["deps", "audit" or "snapshot", _, ..]) throw new ArgumentException();
        bool audit = args[1] == "audit";
        string? target = null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            string value = args[i];
            if (value is "--configfile" || audit && value is "--feed" or "--policy" or "--rid" or "--cache" or "--repository"
                or "--json" or "--sarif" or "--offline" or "--packages")
            {
                if (++i == args.Length || !Value(args[i]) || !values.TryAdd(value, args[i])) throw new ArgumentException();
            }
            else if (target == null && Value(value)) target = Path.GetFullPath(value);
            else throw new ArgumentException();
        }
        string? feed = values.GetValueOrDefault("--feed");
        string? snapshot = FileOption("--offline"), packages = FileOption("--packages");
        if (target == null == (feed == null) || snapshot == null && packages != null || snapshot != null && values.ContainsKey("--cache")
            || feed != null && values.ContainsKey("--repository") || snapshot != null && feed == null && packages == null) throw new ArgumentException();
        return new(args[1], target, feed, FileOption("--policy"), FileOption("--configfile"), values.GetValueOrDefault("--rid"),
            FileOption("--cache"), FileOption("--repository"), FileOption("--json"), FileOption("--sarif"), snapshot, packages);

        static bool Value(string value) => !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');
        string? FileOption(string key) => values.TryGetValue(key, out string? value) ? Path.GetFullPath(value) : null;
    }

    // connect: Creates the HTTP client. An offline audit never calls it.
    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token,
        Func<HttpClient>? connect = null, TimeProvider? time = null)
    {
        if (args is ["deps", "agent-docs", ..]) return await AgentDocs.AgentDocsCommand.RunAsync(args, output, error, token, time);
        if (args is ["deps", "--help" or "-h"] or ["deps", _, "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        AuditCommand options;
        try { options = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }
        if (options.Verb == "policy")
        {
            output.Write(Policy.DefaultText);
            return 0;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            var now = (time ?? TimeProvider.System).GetUtcNow();
            var workspace = Directory.CreateTempSubdirectory("super-deps-");
            try
            {
                connect ??= Connect;
                if (options.Verb == "audit") return await options.AuditAsync(workspace.FullName, output, connect, now, token);
                var configuration = new NuGetConfiguration(options.ConfigFile, workspace.FullName);
                using var client = connect();
                var web = new WebReader(client);
                await Dependencies.Snapshot.CreateAsync(options.Target!, web,
                    new NuGetFeed(web, Audit.NuGetOrg, configuration.Credential(Audit.NuGetOrg)), now, token);
                output.WriteLine($"Snapshot of {now.UtcDateTime:yyyy-MM-dd} written. Copy the whole folder.");
                return 0;
            }
            finally { workspace.Delete(recursive: true); }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Only these two types carry text of this tool. Others may contain an address, a path or a credential.
            error.WriteLine(ex switch
            {
                OperationCanceledException => "Audit cancelled.",
                InvalidDataException or UnavailableException => Printable.Clean(ex.Message),
                JsonException => "Cannot read the project or restored dependency graph.",
                Win32Exception => "The dotnet command and a .NET SDK are required.",
                _ => "The audit failed. Check the input, the outbound HTTP settings and the output paths. Use new output files."
            });
            return 2;
        }
    }

    private async Task<int> AuditAsync(string workspace, TextWriter output, Func<HttpClient> connect, DateTimeOffset now, CancellationToken token)
    {
        // Fail on a bad policy or snapshot before a long restore.
        var policy = Policy.Load(PolicyFile);
        var snapshot = Snapshot == null ? null : Dependencies.Snapshot.Load(Snapshot);
        var configuration = new NuGetConfiguration(ConfigFile, workspace);
        using var client = snapshot == null ? connect() : null;
        var web = client == null ? null : new WebReader(client);
        string? folder = Feed == null ? null : Directory.Exists(Feed) ? Path.GetFullPath(Feed) : configuration.Folder(Feed);
        // Without a network, the packages of the feed are the best guess for what its processes need.
        var set = new PackageSet(workspace, new(Snapshot == null ? configuration : null, Snapshot == null ? null : Packages ?? folder, Cache, Runtime));

        string name;
        (string, string)? manifest = null;
        if (Target != null)
        {
            var map = Target.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) ? null : new SourceMap(Target, Repository);
            name = await set.AddProjectAsync(Target, Path.GetFileName(map?.ManifestFile ?? Target), token);
            if (map != null) manifest = (SourceFile.Read(map.ManifestFile).Text, map.Manifest);
        }
        else
        {
            var source = configuration.Find(Feed!);
            name = "feed " + (folder != null ? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) : source?.Name);
            if (folder != null) await set.AddFolderAsync(folder, token);
            else if (source == null) throw new InvalidDataException("The feed is no folder and no enabled source in the NuGet configuration.");
            else if (web == null) throw new InvalidDataException("An offline audit can only read a feed that is a folder.");
            else await set.AddFeedAsync(new NuGetFeed(web, source.Source, configuration.Credential(source.Source)), token);
        }

        var report = await new Audit(policy, configuration, web, snapshot, now).RunAsync(name, manifest != null, set, token);
        if (Json != null) await ReportFile.SaveAsync(Json, AuditWriter.ToJson(report), token);
        if (Sarif != null) await ReportFile.SaveAsync(Sarif, AuditWriter.ToSarif(report, manifest), token);
        AuditWriter.Table(report, output);
        return report.ExitCode;
    }

    // Feeds and public databases get no client certificate that belongs to a collector.
    internal static HttpClient Connect() =>
        HttpProfile.Resolve(new JobsEnvironment(Environment.GetEnvironmentVariable)).CreateIdentityClient();
}
