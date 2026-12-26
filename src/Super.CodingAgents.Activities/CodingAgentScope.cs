using System.Activities;
using System.ComponentModel;
using System.Net;
using System.Security;
using Super.Extensions;
using Super.Shared;

namespace Super.CodingAgents.Activities;

/// <summary>
/// Decides which coding agent the steps in its body run, in which folder, with which access and for how long. Each
/// step starts the agent and waits until it and every program that it started has ended.
/// </summary>
[DisplayName(Name)]
[Description("Sets the agent, the folder, the access and the limits for the coding agent steps in its body.")]
public sealed class CodingAgentScope : NativeActivity, ISuppressArgumentCapture, IOpenBody
{
    private const string Name = "Coding Agent Scope";
    internal const string BodyDescription = "Steps that run the agent. They cannot suspend the job.";
    internal const string AgentDescription = "Agent to run. Its command line program must be on this machine.";
    internal const string WorkingFolderDescription = "Full path of the folder in which the agent works. It cannot be a whole drive, the home folder of the user or a folder above it.";
    internal const string ApiKeyDescription = "API key of the agent, such as the password of a Credential asset. Only the agent gets it, in its environment.";
    internal const string AccessDescription = "Read only lets the agent read files. Edit files also lets it change files in the folder. The project setting must permit it.";
    internal const string TimeoutDescription = "Longest time for one run. The agent then ends with every program that it started.";
    internal const string MaxTurnsDescription = "Most turns of the agent in one run. Only for Claude Code.";
    internal const string MaxCostUsdDescription = "Claude Code ends a run when its own estimate reaches this amount in US dollars. The bill can be higher.";
    internal const string KeepSessionsDescription = "Let the agent save each conversation in the profile of the user, so that a later step can continue it.";
    internal const string ProgramDescription = "Program of the agent, as a name in PATH or a full path. Blank uses claude or codex. It is never searched in the project folder.";
    internal const string EnvironmentVariablesDescription = "Variables for the agent, such as HTTPS_PROXY. It gets no others of the job, apart from those that programs need to start.";
    internal const string SecretVariablesDescription = "Variables with credentials for the agent, for example for Amazon Bedrock.";

    private static readonly SuspendGuard<CodingAgentScope> Suspension = new("it can run a coding agent");
    private readonly Variable<NoPersistHandle> _noPersist = new();
    // A definition does not change after its first run, so one check is enough. Empty means no problem.
    private string? _problem;

    /// <summary>Creates a Coding Agent Scope activity.</summary>
    public CodingAgentScope()
    {
        DisplayName = Name;
        Constraints.Add(Suspension.CreateConstraint());
    }

    /// <summary>Steps that run the agent. They cannot suspend the job.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <summary>Agent to run.</summary>
    [Description(AgentDescription)]
    public CodingAgent Agent { get; set; }

    /// <summary>Full path of the folder in which the agent works.</summary>
    [RequiredArgument]
    [Description(WorkingFolderDescription)]
    public InArgument<string> WorkingFolder { get; set; } = new();

    /// <summary>API key of the agent. Only the agent gets it.</summary>
    [Description(ApiKeyDescription)]
    public InArgument<SecureString>? ApiKey { get; set; } = new();

    /// <summary>What the agent may do. Defaults to reading.</summary>
    [Description(AccessDescription)]
    public CodingAgentAccess Access { get; set; }

    /// <summary>Longest time for one run. Defaults to 10 minutes.</summary>
    [Description(TimeoutDescription)]
    public InArgument<TimeSpan> Timeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Most turns of the agent in one run. Only for Claude Code.</summary>
    [Description(MaxTurnsDescription)]
    public InArgument<int>? MaxTurns { get; set; } = new();

    /// <summary>Estimated costs in US dollars at which a run ends. Only for Claude Code.</summary>
    [Description(MaxCostUsdDescription)]
    public InArgument<decimal>? MaxCostUsd { get; set; } = new();

    /// <summary>Whether the agent saves each conversation, so that a later step can continue it.</summary>
    [Description(KeepSessionsDescription)]
    public bool KeepSessions { get; set; }

    /// <summary>Program of the agent, as a name in PATH or a full path.</summary>
    [Description(ProgramDescription)]
    public InArgument<string>? Program { get; set; } = new();

    /// <summary>Variables for the agent without secrets.</summary>
    [Description(EnvironmentVariablesDescription)]
    public InArgument<Dictionary<string, string>>? EnvironmentVariables { get; set; } = new();

    /// <summary>Variables with credentials for the agent.</summary>
    [Description(SecretVariablesDescription)]
    public InArgument<Dictionary<string, SecureString>>? SecretVariables { get; set; } = new();

    // Its own inputs are private. The body has the steps of the project, which follow the rules of the project.
    bool IOpenBody.IsBody(System.Activities.Activity child) => ReferenceEquals(child, Body?.Handler);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
        metadata.AddImplementationVariable(_noPersist);
        if (Body?.Handler is null) metadata.AddValidationError($"'{DisplayName}' requires a Body.");
        if (Agent == CodingAgent.Codex && (MaxTurns?.Expression != null || MaxCostUsd?.Expression != null))
            metadata.AddValidationError($"'{DisplayName}' cannot limit turns or costs, because Codex has no such option. Clear both and use Timeout.");
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        _problem ??= Suspension.Inspect(this) ?? string.Empty;
        if (_problem.Length > 0) throw new CodingAgentException(_problem);
        var session = Prepare(context);
        // The settings with the API key belong to this process.
        _noPersist.Get(context).Enter(context);
        context.Properties.Add(CodingAgentSession.Property, session);
        context.ScheduleAction(Body);
    }

    private CodingAgentSession Prepare(NativeActivityContext context)
    {
        AccessPolicy.Demand(context, Access);
        var cli = AgentCli.For(Agent);
        var limit = Timeout.Get(context);
        if (limit <= TimeSpan.Zero || limit > TimeSpan.FromDays(1)) throw new CodingAgentException("Timeout needs a time above zero and up to one day.");
        int? turns = MaxTurns?.Expression is null ? null : MaxTurns.Get(context);
        if (turns is < 1 or > 10_000) throw new CodingAgentException("Max turns needs a number from 1 to 10000.");
        decimal? cost = MaxCostUsd?.Expression is null ? null : MaxCostUsd.Get(context);
        if (cost is < 0.01m or > 100_000m) throw new CodingAgentException("Max cost needs an amount from 0.01 to 100000 US dollars.");
        if (!cli.HasLimits && (turns ?? cost) != null) throw new CodingAgentException($"{cli.Name} has no option for a limit of turns or costs. Use Timeout.");

        var folder = CheckFolder(WorkingFolder.Get(context));
        var variables = new Dictionary<string, string>(CodingAgentSession.Names);
        var secrets = new List<string>();
        foreach (var (name, value) in EnvironmentVariables?.Get(context) ?? []) Add(name, value);
        foreach (var (name, value) in SecretVariables?.Get(context) ?? []) AddSecret(name, value);
        if (variables.ContainsKey(cli.KeyVariable)) throw new CodingAgentException($"Use the API key input instead of the variable {cli.KeyVariable}.");
        if (ApiKey?.Get(context) is { Length: > 0 } key) AddSecret(cli.KeyVariable, key);

        var program = Program?.Get(context);
        if (string.IsNullOrWhiteSpace(program)) program = cli.Program;
        // Only the PATH of the executor counts here. A PATH for the agent must not replace the program.
        var file = ProgramPath.Find(program, Environment.GetEnvironmentVariable("PATH")) ?? throw new CodingAgentException(
            $"Cannot find the program of {cli.Name}. Install it for the user of the robot, add its folder to PATH or enter its full path in Program.");
        return new(cli, file, folder, variables, secrets, Access, limit, turns, cost, KeepSessions);

        void Add(string name, string? value)
        {
            if (string.IsNullOrEmpty(name) || name.Contains('=') || name.Contains('\0') || value is null || value.Contains('\0'))
                throw new CodingAgentException("An environment variable needs a name without '=' and a value.");
            // They hold the access token of the robot and the trace of the job, which the step sets by itself.
            if (name.StartsWith("UIPATH_", StringComparison.OrdinalIgnoreCase) || name.ToUpperInvariant() is "TRACEPARENT" or "TRACESTATE")
                throw new CodingAgentException("An agent cannot get a UIPATH_ variable, TRACEPARENT or TRACESTATE from the workflow.");
            if (!variables.TryAdd(name, value)) throw new CodingAgentException("An environment variable appears twice.");
        }

        void AddSecret(string name, SecureString? value)
        {
            var text = value is null ? null : new NetworkCredential("", value).Password;
            Add(name, text);
            secrets.Add(text!);
        }
    }

    private static string CheckFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder.Contains('\0') || !Path.IsPathFullyQualified(folder))
            throw new CodingAgentException("The working folder of an agent needs a full path.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(full)) throw new CodingAgentException("The working folder of the agent does not exist.");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var names = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        // The home folder holds credentials and the settings of the agent itself. Each folder above it contains them too.
        if (Path.GetDirectoryName(full) == null ||
            home.Length > 0 && (Path.TrimEndingDirectorySeparator(home) + Path.DirectorySeparatorChar).StartsWith(full + Path.DirectorySeparatorChar, names))
            throw new CodingAgentException("An agent cannot work in a whole drive, in the home folder of the user or in a folder above it. Use a folder with only the files that it needs.");
        return full;
    }
}
