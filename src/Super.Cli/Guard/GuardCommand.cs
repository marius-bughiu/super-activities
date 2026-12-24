using System.Diagnostics.CodeAnalysis;
using System.Text;
using Super.Extensions;

namespace Super.Cli.Guard;

/// <summary>Answers the hook that a coding agent runs before a shell command. Every failure ends in a deny.</summary>
internal sealed record GuardCommand(AgentHook Hook, string? Policy, string? Audit)
{
    internal const string Usage = """
        super guard --agent <name> [--policy <file>] [--audit <folder>]

        Reads the input of a tool hook from standard input and answers in the format of the agent.
        Names: claude-code, codex, copilot-cli, gemini-cli, antigravity.
        Commands without uip pass without an answer. Without --policy, changes in the tenant ask first
        and deletions, credential reads and unknown uip commands are denied.
        Each decision adds one JSON line to a daily file in --audit or in the local data folder of the user.
        """;
    private const int MaxInput = 8 * 1024 * 1024;

    /// <summary>
    /// Time for the agent to end its input, time to read the command, and time for everything together. Some agents run
    /// the command if the hook does not answer in time, and the templates give the hook 30 seconds.
    /// </summary>
    internal (TimeSpan Input, TimeSpan Command, TimeSpan Total) Limits { get; init; } =
        (TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));

    /// <summary>The shells that an agent can use if it does not name one. True stands for PowerShell.</summary>
    internal IEnumerable<bool> Shells { get; init; } = OperatingSystem.IsWindows() ? [false, true] : [false];

    internal static int Run(string[] args, Stream input, TextWriter output, TextWriter error)
    {
        if (args is ["guard", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }

        if (!TryParse(args, out var command, out var hook))
        {
            error.WriteLine(Usage);
            // Antigravity continues after a failed hook, so a known agent gets a deny in its own format.
            if (hook == null) return 2;
            output.WriteLine(hook.Write(Decision.Deny, "super guard has invalid options. Fix the hook command."));
            return 0;
        }

        if (command.AnswerInTime(input) is { } answer) output.WriteLine(answer);
        return 0;
    }

    /// <summary>
    /// The answer, or a deny if there is none in time. The policy or the records can be on a network share that does not
    /// respond. The process ends after the answer, also while something still waits.
    /// </summary>
    internal string? AnswerInTime(Stream input)
    {
        var answering = Start(() => Answer(input, DateTime.UtcNow));
        try
        {
            return Task.WaitAny([answering], Limits.Total) == 0 ? answering.GetAwaiter().GetResult()
                : Hook.Write(Decision.Deny, "super guard did not finish in time and denies the command. Check whether the policy file and the audit folder respond.");
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return Hook.Write(Decision.Deny, "super guard failed and denies the command.");
        }
    }

    // A thread of its own for each step. The thread pool starts with a single thread in a small container and can be busy, and
    // the time limits count from here.
    private static Task<T> Start<T>(Func<T> step) => Task.Factory.StartNew(step, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static bool TryParse(string[] args, [NotNullWhen(true)] out GuardCommand? command, out AgentHook? hook)
    {
        (command, hook) = (null, null);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        bool valid = args.Length % 2 == 1;
        for (int i = 1; i + 1 < args.Length; i += 2)
            valid &= args[i] is "--agent" or "--policy" or "--audit" && !string.IsNullOrWhiteSpace(args[i + 1]) &&
                args[i + 1][0] != '-' && values.TryAdd(args[i], args[i + 1]);
        hook = values.TryGetValue("--agent", out string? name) ? Array.Find(AgentHook.All, item => item.Name == name) : null;
        // Every agent sets its own working folder, so a relative folder would spread the records.
        if (!valid || hook == null || values.TryGetValue("--audit", out string? audit) && !Path.IsPathFullyQualified(audit)) return false;
        command = new(hook, values.GetValueOrDefault("--policy"), values.GetValueOrDefault("--audit"));
        return true;
    }

    internal string? Answer(Stream input, DateTime time)
    {
        AgentCall call;
        try
        {
            var reading = Start(() => ReadAll(input));
            if (Task.WaitAny([reading], Limits.Input) < 0) throw new InvalidDataException("The agent did not end the hook input in time.");
            call = Hook.Read(reading.GetAwaiter().GetResult());
        }
        catch (InvalidDataException ex) { return Finish(time, null, new(Decision.Deny, "input", ex.Message)); }
        // Most shell commands end here. They cost no policy, no table and no record.
        if (call.Command is not { } text || !UipCalls.Mentions(text)) return Hook.Write(Decision.None, "");

        var commands = UipCommands.Load();
        GuardPolicy policy;
        try { policy = GuardPolicy.Load(Policy, commands); }
        catch (InvalidDataException ex)
        {
            return Finish(time, call, new(Decision.Deny, "policy", "The policy file is invalid. " + ex.Message));
        }

        IEnumerable<bool> shells = call.PowerShell is { } known ? [known] : Shells;
        // A shell that finds no call has nothing to record.
        var judging = Start(() => shells.Select(powerShell => Judge(text, powerShell, policy, commands))
            .MaxBy(item => (item.Decision, item.Rule != "none"))!);
        var verdict = judging.Wait(Limits.Command) ? judging.Result
            : new(policy.Unknown, "unreadable", "The command mentions uip, but takes too long to read. Run uip as a plain command of its own.");
        return verdict.Rule == "none" ? Hook.Write(Decision.None, "") : Finish(time, call, verdict);
    }

    private sealed record Verdict(Decision Decision, string Rule, string Reason)
    {
        internal IReadOnlyList<ResolvedCommand> Commands { get; init; } = [];
        internal CommandClass? Class { get; init; }
    }

    private static Verdict Judge(string text, bool powerShell, GuardPolicy policy, UipCommands table)
    {
        UipCalls found;
        try { found = UipCalls.Find(text, powerShell); }
        catch (UnreadableCommandException ex)
        {
            return new(policy.Unknown, "unreadable", $"The command mentions uip, but {ex.Message}. Run uip as a plain command of its own.");
        }
        if (found.Calls.Count == 0) return new(Decision.None, "none", "");
        if (policy.Pinned && text.Contains("UIPATH_", StringComparison.OrdinalIgnoreCase))
            return new(Decision.Deny, "tenants", "The policy names tenants or folders, so the command must not touch UIPATH_ variables.");

        var results = found.Calls.Select(call => (Command: table.Resolve(call.Arguments), Call: call))
            .Select(item => (item.Command, Result: policy.Evaluate(item.Call, item.Command))).ToArray();
        var worst = results.MaxBy(item => item.Result.Decision);
        // An allow answer skips the question of the agent, so nothing else may run with it.
        bool plain = found.OnlyCalls && found.Calls.All(call => call.Bare && !call.Arguments.Any(word => word.Contains(ShellScript.Hole)));
        var decision = worst.Result.Decision == Decision.Allow && !plain ? Decision.None : worst.Result.Decision;
        return new(decision, worst.Result.Rule, worst.Result.Reason)
        {
            Commands = results.Select(item => item.Command).ToArray(),
            Class = worst.Command.Class
        };
    }

    // Write the record first. Without one the command does not run.
    private string? Finish(DateTime time, AgentCall? call, Verdict verdict)
    {
        if (verdict.Decision == Decision.Ask && !(Hook.CanAsk && call is { CanAsk: true }))
            verdict = verdict with
            {
                Decision = Decision.Deny,
                Reason = verdict.Reason + " The policy asks first, but this hook cannot ask. Run the command yourself or change the policy."
            };
        try
        {
            var record = GuardRecord.Create(time, Hook, call, verdict.Decision, verdict.Rule, verdict.Commands, verdict.Class);
            AuditFile.Append(Audit ?? AuditFile.DefaultFolder(), time, record.ToJsonString());
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return Hook.Write(Decision.Deny, "super guard cannot write its audit record and denies the command. Check the audit folder.");
        }
        return Hook.Write(verdict.Decision, "super guard: " + verdict.Reason);
    }

    private static ReadOnlyMemory<byte> ReadAll(Stream input)
    {
        var buffer = new MemoryStream();
        byte[] part = new byte[64 * 1024];
        for (int count; (count = input.Read(part)) > 0; buffer.Write(part, 0, count))
            if (buffer.Length + count > MaxInput) throw new InvalidDataException("The hook input is larger than 8 MiB.");
        // Windows PowerShell adds a byte order mark when it pipes text.
        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        return bytes.Span.StartsWith(Encoding.UTF8.Preamble) ? bytes[3..] : bytes;
    }
}
