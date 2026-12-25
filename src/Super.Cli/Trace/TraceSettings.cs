using System.Net.Http.Headers;
using Super.Cli.Dependencies;
using Super.Extensions;

namespace Super.Cli.Trace;

/// <summary>A token or a tenant for one server. The text of a record would print it.</summary>
internal sealed record TraceCredential(Uri Server, AuthenticationHeaderValue? Authorization, string? Tenant = null) : ServerCredential(Server)
{
    protected override void Add(HttpRequestHeaders headers)
    {
        headers.Authorization = Authorization;
        if (Tenant != null) headers.Add("X-Scope-OrgID", Tenant);
    }

    public override string ToString() => nameof(TraceCredential);
}

/// <summary>
/// Where traces come from. Only the person who starts the command or the server chooses this. A tool of the MCP server
/// gets a job key and nothing else, so a model cannot send a credential to another address.
/// </summary>
internal sealed class TraceSettings
{
    internal const string Options = """
          --backend <name>        appinsights, loganalytics, tempo, jaeger or snapshots. Or set SUPER_TRACE_BACKEND.
          --source <value>        Application ID, workspace ID, server address or folder. Or set SUPER_TRACE_SOURCE.
          --project <folder>      Find the file and IdRef in this UiPath project.
          --lookback <days>       Search this far back, 1 to 730. The default is 7.
          --max-output <bytes>    Summarize more than this, 10000 to 10000000. The default is 40000.
          --tenant <name>         Tempo only. The tenant for X-Scope-OrgID.
          --service <name>        Jaeger only. The service name, if its storage needs one to search.

        appinsights and loganalytics sign in with Microsoft Entra ID. For tempo and jaeger set SUPER_TRACE_AUTHORIZATION
        to the value of the Authorization header if the server needs one.
        """;

    private const string NoKeys = "Application Insights and Log Analytics are read with Microsoft Entra ID only. " +
        "API keys, connection strings and SUPER_TRACE_AUTHORIZATION are not accepted. Remove it and sign in, for example with az login.";

    private readonly Func<HttpClient, ITraceBackend> _create;
    private readonly Func<HttpClient> _connect;
    private readonly string? _project;

    internal string Backend { get; }
    internal int Size { get; }

    internal TraceSettings(CommandOptions options, Func<string, string?> environment, Func<HttpClient>? connect = null, Func<HttpClient, Azure.Core.TokenCredential>? signIn = null, TimeProvider? time = null)
    {
        string? Setting(string option, string variable) => options.Take(option) ?? (environment(variable) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null);
        Backend = Setting("--backend", "SUPER_TRACE_BACKEND") ?? throw new InvalidDataException("Choose where the traces are with --backend or SUPER_TRACE_BACKEND.");
        string? source = Setting("--source", "SUPER_TRACE_SOURCE"), authorization = environment("SUPER_TRACE_AUTHORIZATION");
        bool azure = Backend is "appinsights" or "loganalytics";
        if (options.Take("--api-key") != null || !string.IsNullOrEmpty(environment("SUPER_TRACE_API_KEY")) || azure && !string.IsNullOrEmpty(authorization))
            throw new InvalidDataException(NoKeys);
        if (source == null) throw new InvalidDataException("Name the resource, server or folder with --source or SUPER_TRACE_SOURCE.");
        int days = options.Number("--lookback", 7, 1, 730);
        Size = options.Number("--max-output", TraceReport.DefaultSize, TraceReport.LeastSize, TraceReport.MostSize);
        _project = options.Take("--project") is { } project ? Path.GetFullPath(project) : null;
        string? tenant = Backend == "tempo" ? options.Take("--tenant") : null, service = Backend == "jaeger" ? options.Take("--service") : null;
        _connect = connect ?? Connect;
        time ??= TimeProvider.System;

        switch (Backend)
        {
            case "appinsights" or "loganalytics":
                if (!Guid.TryParseExact(source, "D", out var resource) || resource == Guid.Empty)
                    throw new InvalidDataException((Backend == "appinsights" ? "Set --source to the Application ID, a GUID under API Access of the resource. "
                        : "Set --source to the Workspace ID, a GUID on the overview of the workspace. ") + NoKeys);
                var store = Backend == "appinsights" ? AzureLogs.ApplicationInsights : AzureLogs.LogAnalytics;
                AzureLogs.RequireAllowed(environment("AZURE_TOKEN_CREDENTIALS"));
                signIn ??= AzureLogs.SignIn;
                _create = client => new AzureLogs(store, resource, days, client, signIn(client));
                break;
            case "tempo" or "jaeger":
                var server = Address(source);
                AuthenticationHeaderValue? header = null;
                if (!string.IsNullOrWhiteSpace(authorization) && (!AuthenticationHeaderValue.TryParse(authorization, out header) || header.Parameter == null))
                    throw new InvalidDataException("Set SUPER_TRACE_AUTHORIZATION to a scheme and a value, such as Bearer and a token.");
                bool jaeger = Backend == "jaeger";
                _create = client => new OtlpTraces(jaeger, server, days, service, new TraceCredential(server, header, tenant), client, time);
                break;
            case "snapshots":
                string folder = Path.GetFullPath(source);
                if (!Directory.Exists(folder)) throw new InvalidDataException("The snapshot folder does not exist.");
                _create = _ => new SnapshotFolder(folder);
                break;
            default:
                throw new InvalidDataException("Use appinsights, loganalytics, tempo, jaeger or snapshots for the backend.");
        }
    }

    internal async Task<TraceReport> ReadAsync(string view, Guid job, int top, CancellationToken token)
    {
        // The project can change while the server runs, so read it each time.
        var project = _project == null ? null : new ProjectIndex(_project);
        using var client = Backend == "snapshots" ? null : _connect();
        var trace = await _create(client!).ReadAsync(job, token);
        return TraceReport.Create(view, job, Backend, trace, project, Size, top);
    }

    internal static Guid JobKey(string? text) => Guid.TryParseExact(text, "D", out var key) && key != Guid.Empty ? key
        : throw new InvalidDataException("Use the job key from Orchestrator, a GUID such as 813bc423-dc95-4196-9094-f0dca4d57a4e.");

    /// <summary>Only these types carry text of this tool. Others may contain an address, a path or a credential.</summary>
    internal static string Explain(Exception error) => error switch
    {
        OperationCanceledException => "Cancelled.",
        InvalidDataException or UnavailableException => Printable.Clean(error.Message, 500),
        _ => "Cannot read the trace. Check the source, the project folder and the outbound HTTP settings."
    };

    private static Uri Address(string source)
    {
        if (!Uri.TryCreate(source.TrimEnd('/') + "/", UriKind.Absolute, out var server) || server.UserInfo.Length != 0 || server.Query.Length != 0 || server.Fragment.Length != 0 ||
            server.Scheme != Uri.UriSchemeHttps && !(server.Scheme == Uri.UriSchemeHttp && server.IsLoopback))
            throw new InvalidDataException("Set --source to the https address of the server without credentials or a query. Only a server on this computer can use http.");
        return server;
    }

    private static HttpClient Connect() => HttpProfile.Resolve(new JobsEnvironment(Environment.GetEnvironmentVariable)).CreateIdentityClient();
}
