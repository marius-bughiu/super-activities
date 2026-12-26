using System.Activities;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security;
using Super.Extensions;
using Super.Shared;
using UiPath.Robot.Activities.Api;

namespace Super.Mcp.Activities;

/// <summary>
/// Connects to a Model Context Protocol server for the activities in its body. It starts a local server and ends it,
/// with every process that it started, on success, failure and cancellation.
/// </summary>
[DisplayName(Name)]
[Description("Connects to a Model Context Protocol server for the activities in its body.")]
public sealed class McpClientScope : NativeActivity, ISuppressArgumentCapture, IOpenBody
{
    private const string Name = "MCP Client Scope";
    internal const string BodyDescription = "Steps that use the server. They cannot suspend the job.";
    internal const string TransportDescription = "How to reach the server. Stdio starts a program on this machine. Streamable HTTP uses a URL.";
    internal const string CommandDescription = "Stdio: program to start, as a name in PATH or a full path. It is never searched in the project folder.";
    internal const string ArgumentsDescription = "Stdio: arguments of the program, one text for each. npx, uvx and similar programs need a package with its exact version.";
    internal const string EnvironmentVariablesDescription = "Stdio: variables for the server. The allow-list must name them. It gets no others of the job, apart from those that programs need to start.";
    internal const string SecretVariablesDescription = "Stdio: variables with credentials, such as an API key from a Credential asset. The allow-list must name them.";
    internal const string WorkingFolderDescription = "Stdio: full path of the folder in which the server starts. Blank uses the current directory of the job.";
    internal const string AllowUnpinnedPackageDescription = "Stdio: let npx, uvx or docker run whatever version is the newest. A new release then runs without a review.";
    internal const string UrlDescription = "Streamable HTTP: address of the server. It needs https, except on this machine.";
    internal const string HeadersDescription = "Streamable HTTP: extra request headers without secrets.";
    internal const string SecretHeadersDescription = "Streamable HTTP: request headers with credentials, such as an API key from a Credential asset.";
    internal const string BearerTokenDescription = "Streamable HTTP: access token for the Authorization header, for example from Get OAuth Token.";
    internal const string TokenEndpointDescription = "Streamable HTTP: address where the scope gets its own access token with the OAuth client credentials grant.";
    internal const string ClientIdDescription = "Streamable HTTP: client ID for the token endpoint, such as the user name of a Credential asset.";
    internal const string ClientSecretDescription = "Streamable HTTP: client secret for the token endpoint, such as the password of a Credential asset.";
    internal const string ScopesDescription = "Streamable HTTP: OAuth scopes to request, separated by spaces.";
    internal const string ProtocolVersionDescription = "Revision of the protocol. Automatic takes the newest one that both sides support.";
    internal const string ConnectTimeoutDescription = "Longest time until the server is ready. A first start with npx or uvx includes the download.";
    internal const string RequestTimeoutDescription = "Longest time for one request, including its answer and all pages of a list.";
    internal const string ServerNameDescription = "Name of the server in audit records. Blank uses the host or the program.";

    private static readonly SuspendGuard<McpClientScope> Suspension = new("it uses an MCP server");
    private readonly Variable<McpConnection?> _connection = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly ActivityAction<Func<CancellationToken, Task>> _step = AsyncStep.Create();
    // A definition does not change after its first run, so one check is enough. Empty means no problem.
    private string? _problem;

    /// <summary>Creates an MCP Client Scope activity.</summary>
    public McpClientScope()
    {
        DisplayName = Name;
        Constraints.Add(Suspension.CreateConstraint());
    }

    /// <summary>Steps that use the server. They cannot suspend the job.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <summary>How to reach the server.</summary>
    [Description(TransportDescription)]
    public McpServerTransport Transport { get; set; }

    /// <summary>Program that is the server, as a name in PATH or a full path. For stdio.</summary>
    [Description(CommandDescription)]
    public InArgument<string>? Command { get; set; } = new();

    /// <summary>Arguments of the program, one text for each. For stdio.</summary>
    [Description(ArgumentsDescription)]
    public InArgument<string[]>? Arguments { get; set; } = new();

    /// <summary>Variables for the server without secrets. For stdio.</summary>
    [Description(EnvironmentVariablesDescription)]
    public InArgument<Dictionary<string, string>>? EnvironmentVariables { get; set; } = new();

    /// <summary>Variables with credentials for the server. For stdio.</summary>
    [Description(SecretVariablesDescription)]
    public InArgument<Dictionary<string, SecureString>>? SecretVariables { get; set; } = new();

    /// <summary>Full path of the folder in which the server starts. For stdio.</summary>
    [Description(WorkingFolderDescription)]
    public InArgument<string>? WorkingFolder { get; set; } = new();

    /// <summary>Whether a package launcher may run a package without an exact version. For stdio.</summary>
    [Description(AllowUnpinnedPackageDescription)]
    public bool AllowUnpinnedPackage { get; set; }

    /// <summary>Address of the server. For Streamable HTTP.</summary>
    [Description(UrlDescription)]
    public InArgument<string>? Url { get; set; } = new();

    /// <summary>Extra request headers without secrets. For Streamable HTTP.</summary>
    [Description(HeadersDescription)]
    public InArgument<Dictionary<string, string>>? Headers { get; set; } = new();

    /// <summary>Request headers with credentials. For Streamable HTTP.</summary>
    [Description(SecretHeadersDescription)]
    public InArgument<Dictionary<string, SecureString>>? SecretHeaders { get; set; } = new();

    /// <summary>Access token for the Authorization header. For Streamable HTTP.</summary>
    [Description(BearerTokenDescription)]
    public InArgument<SecureString>? BearerToken { get; set; } = new();

    /// <summary>Where the scope gets its own access token with the OAuth client credentials grant. For Streamable HTTP.</summary>
    [Description(TokenEndpointDescription)]
    public InArgument<string>? TokenEndpoint { get; set; } = new();

    /// <summary>Client ID for the token endpoint. For Streamable HTTP.</summary>
    [Description(ClientIdDescription)]
    public InArgument<string>? ClientId { get; set; } = new();

    /// <summary>Client secret for the token endpoint. For Streamable HTTP.</summary>
    [Description(ClientSecretDescription)]
    public InArgument<SecureString>? ClientSecret { get; set; } = new();

    /// <summary>OAuth scopes to request, separated by spaces. For Streamable HTTP.</summary>
    [Description(ScopesDescription)]
    public InArgument<string>? Scopes { get; set; } = new();

    /// <summary>Revision of the protocol.</summary>
    [Description(ProtocolVersionDescription)]
    public McpProtocolVersion ProtocolVersion { get; set; }

    /// <summary>Longest time until the server is ready. Defaults to one minute.</summary>
    [Description(ConnectTimeoutDescription)]
    public InArgument<TimeSpan> ConnectTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Longest time for one request. Defaults to one minute.</summary>
    [Description(RequestTimeoutDescription)]
    public InArgument<TimeSpan> RequestTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Name of the server in audit records.</summary>
    [Description(ServerNameDescription)]
    public InArgument<string>? ServerName { get; set; } = new();

    // Its own inputs are private. The body has the steps of the project, which follow the rules of the project.
    bool IOpenBody.IsBody(System.Activities.Activity child) => ReferenceEquals(child, Body?.Handler);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
        metadata.AddImplementationVariable(_connection);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationDelegate(_step);
        if (Body?.Handler is null) metadata.AddValidationError($"'{DisplayName}' requires a Body.");
        bool stdio = Transport == McpServerTransport.Stdio;
        if (stdio ? IsEmpty(Command) : IsEmpty(Url))
            metadata.AddValidationError($"'{DisplayName}' requires a {(stdio ? "Command" : "URL")}.");
    }

    private static bool IsEmpty(Argument? argument) => argument?.Expression is null;

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        _problem ??= Suspension.Inspect(this) ?? string.Empty;
        if (_problem.Length > 0) throw new McpException(_problem);
        var limit = Positive(ConnectTimeout.Get(context), "Connect timeout");
        var connection = Prepare(context, Positive(RequestTimeout.Get(context), "Request timeout"));
        // A server cannot move to another process.
        _noPersist.Get(context).Enter(context);
        _connection.Set(context, connection);
        context.ScheduleAction(_step, cancellation => connection.OpenAsync(limit, cancellation), OnOpened);
    }

    private static TimeSpan Positive(TimeSpan value, string name) =>
        value > TimeSpan.Zero && value <= TimeSpan.FromDays(1) ? value : throw new McpException($"{name} needs a time above zero and up to one day.");

    private McpConnection Prepare(NativeActivityContext context, TimeSpan timeout)
    {
        var settings = SuperExtensions.SettingsForRun(context);
        if (settings is not RunConfiguration run || run.Disabled)
            throw new McpException("The MCP activities cannot read their allow-list while SUPER_DISABLED turns off the settings of Super.");
        // Such an operator permits no run without the policy, and it can narrow the list. Super Initialize fails the job, but
        // not every workflow has one.
        if (run.Central.Blocks)
            throw new McpException($"There is no valid signed policy ({run.Central.Reason}), and Super.Policy.FailMode does not permit a run without one.");
        McpPolicy policy;
        try { policy = McpPolicy.Read(run.ResolveOptional(McpSettingKeys.AllowedServers), limited: run.Enforces(McpSettingKeys.AllowedServers)); }
        catch (Exception error) when (error is not McpException && !ExceptionGuard.IsFatal(error))
        {
            throw new McpException($"Cannot read the allow-list for MCP. Check the source of {McpSettingKeys.AllowedServers}.");
        }

        string? label = ServerName?.Get(context);
        if (Transport == McpServerTransport.StreamableHttp)
        {
            var url = ReadUrl(Url?.Get(context));
            var target = new McpTarget(Or(label, url.IdnHost), Url: url);
            policy.Demand(target);
            var http = ReadProfile(settings);
            var headers = ReadHeaders(context);
            var credentials = ReadCredentials(context, http, url);
            if (credentials != null && headers.Any(header => header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
                throw new McpException("Use a bearer token, an Authorization header or a token endpoint, but only one of them.");
            return new(target, policy, () => new HttpTransport(http, url, headers, credentials),
                transport => new(transport, ProtocolVersion, timeout, credentials != null));
        }

        string command = Command?.Get(context) ?? "";
        var arguments = Arguments?.Get(context) ?? [];
        if (arguments.Any(argument => argument is null)) throw new McpException("An argument of the program is missing.");
        var variables = ReadVariables(context);
        var program = new McpTarget(Or(label, PackageLauncher.NameOf(command)), Command: command, Arguments: arguments,
            Variables: variables.Select(variable => variable.Key).ToList());
        policy.Demand(program);
        if (!AllowUnpinnedPackage && PackageLauncher.Check(command, arguments) is { } problem)
            throw new McpException(problem == PackageProblem.Unclear
                ? $"{program.Label} has an unknown option in front of the package or image, so the scope cannot tell which one runs. " +
                    "Write the option and its value as one argument, such as --option=value, or select \"Allow unpinned package\"."
                : $"{program.Label} would run the newest version of a package. Add the exact version to its name, such as " +
                    "@scope/name@1.2.3 for npx, name==1.2.3 for uvx or name@sha256:... for docker, or select \"Allow unpinned package\".");
        Dictionary<string, string> environment;
        try { environment = ChildEnvironment.Create(variables); }
        // Its message is fixed text of this library.
        catch (ArgumentException error) { throw new McpException(error.Message); }
        string? folder = WorkingFolder?.Get(context) is { Length: > 0 } text ? text : null;
        if (folder != null && !Path.IsPathFullyQualified(folder)) throw new McpException("The working folder of an MCP server needs a full path.");
        return new(target: program, policy, () => Launch(command, arguments, environment, folder), transport => new(transport, ProtocolVersion, timeout));
    }

    private static string Or(string? label, string fallback) => string.IsNullOrWhiteSpace(label) ? fallback : label.Trim();

    private static McpTransport Launch(string command, string[] arguments, Dictionary<string, string> environment, string? folder)
    {
        // The allow-list names the program that the executor would find. A PATH for the server must not replace it.
        var file = ProgramPath.Find(command, Environment.GetEnvironmentVariable("PATH")) ?? throw new McpConnectionException(
            $"Cannot find the program {PackageLauncher.NameOf(command)}. Install it, add its folder to PATH or use its full path.");
        try { return new StdioTransport(ChildProcess.Start(file, arguments, environment, folder)); }
        // Its message is fixed text of this library.
        catch (ProgramStartException error) { throw new McpConnectionException("The MCP server did not start. " + error.Message); }
    }

    private static Uri ReadUrl(string? text)
    {
        if (text is { Length: <= 2048 } && !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) && !text.Contains('\\') &&
            Uri.TryCreate(text, UriKind.Absolute, out var url) && url.UserInfo.Length == 0 && url.Fragment.Length == 0 && !text.Contains('#') &&
            (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)) return url;
        throw new McpException("The URL of an MCP server needs https without a user name or a fragment. Plain http works only on this machine.");
    }

    // SUPER_DISABLED or a broken setting must not send credentials through another proxy or trust store.
    private static OutboundHttp ReadProfile(UiPath.Activities.Api.Base.IActivitiesSettingsReader settings)
    {
        try { return OutboundHttp.Resolve(settings); }
        catch (Exception error) when (!ExceptionGuard.IsFatal(error))
        {
            throw new McpException("Cannot read the outbound HTTP settings. Check Super.Extensions.OutboundHttp.");
        }
    }

    private List<KeyValuePair<string, string>> ReadHeaders(NativeActivityContext context)
    {
        var headers = new List<KeyValuePair<string, string>>(Headers?.Get(context) ?? []);
        headers.AddRange((SecretHeaders?.Get(context) ?? []).Select(item => KeyValuePair.Create(item.Key, OAuthEndpoint.Read(item.Value) ?? "")));
        if (OAuthEndpoint.Read(BearerToken?.Get(context)) is { } token)
        {
            if (token.Length == 0 || token.Any(c => c is < '!' or > '~')) throw new McpException("The bearer token is empty or has invalid characters.");
            headers.Add(new("Authorization", "Bearer " + token));
        }
        if (headers.Any(header => !HttpHeaders.Check(header.Key, header.Value)) ||
            headers.Select(header => header.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Count)
            throw new McpException("A header has an invalid name or value, appears twice or belongs to the protocol itself.");
        return headers;
    }

    private ClientCredentials? ReadCredentials(NativeActivityContext context, OutboundHttp http, Uri url)
    {
        string? endpoint = TokenEndpoint?.Get(context), client = ClientId?.Get(context), secret = OAuthEndpoint.Read(ClientSecret?.Get(context));
        if (string.IsNullOrEmpty(endpoint) && string.IsNullOrEmpty(client) && string.IsNullOrEmpty(secret)) return null;
        try { return new(http.Profile, endpoint ?? "", client ?? "", secret ?? "", Scopes?.Get(context) ?? "", url); }
        catch (OAuthFailure)
        {
            throw new McpException("OAuth needs an https token endpoint, a client ID and a client secret. Check them and the scopes.");
        }
    }

    private List<KeyValuePair<string, string>> ReadVariables(NativeActivityContext context)
    {
        var variables = new List<KeyValuePair<string, string>>(EnvironmentVariables?.Get(context) ?? []);
        variables.AddRange((SecretVariables?.Get(context) ?? []).Select(item => KeyValuePair.Create(item.Key, OAuthEndpoint.Read(item.Value) ?? "")));
        return variables;
    }

    private void OnOpened(NativeActivityContext context, ActivityInstance step)
    {
        var connection = _connection.Get(context)!;
        if (!connection.Connected || context.IsCancellationRequested)
        {
            Close(context, connection);
            return;
        }
        DiagnosticLog.Write(context.GetExtension<IExecutorRuntime>(), string.Empty,
            $"{DisplayName} uses the MCP server {connection.Target.Label} with the protocol revision {connection.Session.Version}.", TraceEventType.Information);
        context.Properties.Add(McpConnection.Property, connection);
        context.ScheduleAction(Body, OnBody, OnFault);
    }

    private void OnFault(NativeActivityFaultContext context, Exception failure, ActivityInstance body)
    {
        _connection.Get(context)!.Failure = failure;
        // Stop the other branches of the body before the server ends. OnBody runs after that.
        context.CancelChild(body);
        context.HandleFault();
    }

    private void OnBody(NativeActivityContext context, ActivityInstance body) => Close(context, _connection.Get(context)!);

    private void Close(NativeActivityContext context, McpConnection connection)
    {
        connection.Closing = true;
        connection.Hurry = context.IsCancellationRequested;
        context.ScheduleAction(_step, _ => connection.CloseAsync(), OnClosed);
    }

    private void OnClosed(NativeActivityContext context, ActivityInstance step)
    {
        var connection = _connection.Get(context)!;
        if (!connection.Connected && connection.StartErrors is { Text.Length: > 0 } errors)
            SuperExtensions.LogDiagnostic(context, "SUPER-D027", $"The MCP server {connection.Target.Label} was not ready. The end of its error output: " +
                Clean(errors, context));
        // An exception from a canceled activity would abort the whole workflow.
        if (context.IsCancellationRequested) context.MarkCanceled();
        else if (connection.Failure is { } failure) ExceptionDispatchInfo.Throw(failure);
    }

    // A server can write its whole configuration there. Remove what this scope knows to be secret, then what looks like it.
    private string Clean(ProgramErrors errors, NativeActivityContext context)
    {
        var known = errors.Without(ReadVariables(context).Select(item => item.Value), ValueRedaction.RedactedValue);
        var text = new string(known.Select(c => c == '\n' || !char.IsControl(c) ? c : ' ').ToArray()).Trim();
        return ValueRedaction.ForRun(context).Redact(text) ?? ValueRedaction.RedactedValue;
    }

    /// <inheritdoc />
    protected override void Cancel(NativeActivityContext context)
    {
        // The default would refuse to schedule the end of the server. An end that is already scheduled must still run.
        if (_connection.Get(context) is not { Closing: true }) context.CancelChildren();
    }

    /// <inheritdoc />
    protected override void Abort(NativeActivityAbortContext context)
    {
        // The workflow is over and cannot run another step.
        _connection.Get(context)?.Kill();
        base.Abort(context);
    }
}
