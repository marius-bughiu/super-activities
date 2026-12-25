using System.Globalization;
using System.Text.Json;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Cli;

internal sealed record JobsCommand(OrchestratorDeployment Deployment, OrchestratorFolder Folder,
    string? Scope, int PageSize)
{
    private const string Usage = """
        super jobs <deployment> <folder> <authentication> [--page-size 1..100]

        Choose one deployment
          --deployment cloud --organization <name> --tenant <name> [--url <HTTPS authority>]
          --deployment suite --organization <name> --tenant <name> --url <HTTPS authority>
          --deployment standalone --url <HTTPS base URL>

        Choose one folder
          --folder-id <number> | --folder-key <GUID> | --folder-path <path> | --folder-path-encoded <path>

        Choose one authentication method
          --auth external --scope <scope>    Set SUPER_ORCHESTRATOR_CLIENT_ID and SUPER_ORCHESTRATOR_CLIENT_SECRET.
          --auth pat                         Set SUPER_ORCHESTRATOR_PAT.

        Only use a trusted URL. The command writes the total count and jobs as JSON.
        """;

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken token, Func<JobsCommand, CancellationToken, Task<JobList>>? list = null)
    {
        if (args is ["jobs", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }

        JobsCommand command;
        try { command = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            var result = await (list ?? ListAsync)(command, token);
            // Keep the output contract explicit if the client later adds more job fields.
            output.WriteLine(JsonSerializer.Serialize(new
            {
                result.Count,
                Jobs = result.Jobs.Select(job => new { job.Id, job.Key, job.State })
            }, JsonSerializerOptions.Web));
            return 0;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Transport, certificate and configuration errors may contain secrets.
            error.WriteLine(ex switch
            {
                OrchestratorException failure => failure.Message,
                OperationCanceledException when token.IsCancellationRequested => "Job listing cancelled.",
                _ => "Cannot list jobs. Check credentials, folder access and outbound HTTP settings."
            });
            return 2;
        }
    }

    /// <summary>For another command that takes the options of this one.</summary>
    internal static Task<JobList> ListAsync(string[] args, CancellationToken token)
    {
        try { return ListAsync(Parse(args), token); }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new InvalidDataException("Check the options for Orchestrator. super jobs --help lists them.");
        }
    }

    private static async Task<JobList> ListAsync(JobsCommand command, CancellationToken token)
    {
        using var client = command.Bind(new JobsEnvironment(Environment.GetEnvironmentVariable));
        return await client.ListJobsAsync(command.Folder, command.PageSize, token);
    }

#pragma warning disable SUPEREXP001
    internal OrchestratorClient Bind(JobsEnvironment settings) => Bind(Deployment, Scope, settings);

    internal static OrchestratorClient Bind(OrchestratorDeployment deployment, string? scope, JobsEnvironment settings) => scope == null
        ? OrchestratorClient.WithPersonalAccessToken(deployment, settings)
        : OrchestratorClient.WithExternalApplication(deployment, settings, scope);
#pragma warning restore SUPEREXP001

    /// <summary>Pairs of an option and its value, from the given position on.</summary>
    internal static Dictionary<string, string> Options(string[] args, int start)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = start; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith('-') ||
                args[i + 1].Any(char.IsControl) || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException();
        }
        return options;
    }

    /// <summary>Takes the deployment and the authentication out of the options. The scope is null for a personal token.</summary>
    internal static (OrchestratorDeployment Deployment, string? Scope) Connection(Dictionary<string, string> options)
    {
        string? Take(string key) => options.Remove(key, out var value) ? value : null;
        Uri? url = null;
        if (Take("--url") is { } address && !Uri.TryCreate(address, UriKind.Absolute, out url))
            throw new ArgumentException();
        var deployment = (Take("--deployment"), Take("--organization"), Take("--tenant"), url) switch
        {
            ("cloud", { } org, { } tenant, _) => OrchestratorDeployment.Cloud(org, tenant, url),
            ("suite", { } org, { } tenant, { } host) => OrchestratorDeployment.Suite(host, org, tenant),
            ("standalone", null, null, { } host) => OrchestratorDeployment.Standalone(host),
            _ => throw new ArgumentException()
        };
        return (deployment, (Take("--auth"), Take("--scope")) switch
        {
            ("external", { } value) => value,
            ("pat", null) => null,
            _ => throw new ArgumentException()
        });
    }

    private static JobsCommand Parse(string[] args)
    {
        var options = Options(args, 1);
        string? Take(string key) => options.Remove(key, out var value) ? value : null;
        var (deployment, scope) = Connection(options);
        var folder = (Take("--folder-id"), Take("--folder-key"), Take("--folder-path"), Take("--folder-path-encoded")) switch
        {
            ({ } id, null, null, null) when long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                => OrchestratorFolder.ById(number),
            (null, { } key, null, null) => OrchestratorFolder.ByKey(Guid.ParseExact(key, "D")),
            (null, null, { } path, null) => OrchestratorFolder.ByPath(path),
            (null, null, null, { } path) => OrchestratorFolder.ByPath(path, encoded: true),
            _ => throw new ArgumentException()
        };
        int pageSize = 100;
        if (Take("--page-size") is { } size &&
            (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize) || pageSize is < 1 or > 100))
            throw new ArgumentException();
        if (options.Count != 0) throw new ArgumentException();
        return new(deployment, folder, scope, pageSize);
    }
}
