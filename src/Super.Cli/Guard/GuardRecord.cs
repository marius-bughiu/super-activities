using System.Text;
using System.Text.Json.Nodes;
using Super.Shared;

namespace Super.Cli.Guard;

/// <summary>
/// One audit record in version 1.2.0 of the docs/telemetry/security schema. Command text is hidden unless
/// this class knows that it is harmless, so a new secret option of the UiPath CLI stays out without a change here.
/// </summary>
internal static class GuardRecord
{
    private const string Agent = SecurityEnvelope.Prefix + "agent.";
    private const string Hidden = "***";
    private const int MaxText = 512, MaxCommand = 4096;

    // Options whose value names a place, a format or the sign-in to use. Everything else is hidden.
    internal static readonly HashSet<string> Places =
    [
        "--tenant", "--tenant-id", "--folder", "--folder-id", "--folder-key", "--folder-path", "--target-folder-key",
        "--target-folder-path", "--parent-folder-key", "--parent-folder-path", "--project-dir", "--project-path",
        "--solution-folder", "--output", "--log-level", "--limit", "--offset", "--version", "--package-version",
        "--release-key", "--job-key", "--process-key", "--queue-key", "--state", "--profile"
    ];
    // Options without a value. Behind any other unknown option the next word counts as its value.
    private static readonly HashSet<string> Flags =
    [
        "--yes", "--force", "--all", "--all-folders", "--all-fields", "--dry-run", "--local", "--remote", "--verbose", "--overwrite",
        "--interactive", "--no-interactive",
        "--no-browser", "--include-prerelease", "--personal-workspace", "--shared-libraries", "--allow-any-feed", "--skip-build",
        "--skip-validation", "--skip-analyze", "--skip-imports", "--skip-dependency-optimization", "--split-packages",
        "--include-sources", "--no-include-sources", "--exclude-configured-sources", "--stop-on-rule-violation"
    ];
    private static readonly string[] ProjectFiles = [".xaml", ".cs", ".uiproj", ".uipx", ".nupkg", ".flow", ".bpmn"];
    private static readonly Lazy<SecretScanner> Scanner = new(() => new());

    internal static JsonObject Create(DateTime time, AgentHook hook, AgentCall? call, Decision decision, string rule,
        IReadOnlyList<ResolvedCommand> commands, CommandClass? kind)
    {
        // The hook runs before the command, so the outcome only says that something was reported.
        var fields = SecurityEnvelope.Create(time, "agent.command", 1, "Reported", "1.2.0");
        Text("host.name", Environment.MachineName);
        Text("user.name", Environment.UserName);
        fields[Agent + "name"] = hook.Name;
        Text(Agent + "session.id", call?.Session);
        Text(Agent + "tool_call.id", call?.CallId);
        Text(Agent + "cwd", call?.Folder);
        if (GitHead.Read(call?.Folder) is { } commit) fields[Agent + "git.commit"] = commit;
        var text = new StringBuilder();
        for (int i = 0; i < commands.Count && text.Length < MaxCommand; i++) text.Append(i == 0 ? "" : "; ").Append(Describe(commands[i]));
        fields[Agent + "command"] = text.Length == 0 ? "(not readable)" : text.ToString(0, Math.Min(text.Length, MaxCommand));
        if (kind is { } known) fields[Agent + "command_class"] = UipCommands.Name(known);
        fields[Agent + "decision"] = decision.ToString().ToLowerInvariant();
        fields[Agent + "rule"] = rule;
        return fields;

        void Text(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && value.Length <= MaxText && IsHarmless(value)) fields[name] = value;
        }
    }

    /// <summary>The command with its options. Values and arguments show only when they are known to be harmless.</summary>
    internal static string Describe(ResolvedCommand command)
    {
        var text = new StringBuilder("uip");
        if (command.Path.Length > 0) text.Append(' ').Append(command.Path);

        string? option = null;
        bool argument = false;
        foreach (string word in command.Rest)
        {
            text.Append(' ');
            string name = word.IndexOf('=') is > 0 and var equals ? word[..equals] : word;
            // A word behind an option can always be its value, also when it looks like another option.
            if (option == null && IsOption(name))
            {
                text.Append(IsHarmless(name) ? name : Hidden);
                bool joined = word.Length > name.Length;
                if (joined) text.Append('=').Append(Value(name, word[(name.Length + 1)..]));
                option = joined || Flags.Contains(name) ? null : name;
            }
            else if (option != null)
            {
                text.Append(Value(option, word));
                option = null;
            }
            else
            {
                // Only the first argument is a name or a key. A second one can be the value of an asset.
                text.Append(!argument && (command.Class == null ? IsWord(word) : IsReference(word)) ? word : Hidden);
                argument = true;
            }
        }
        return text.ToString();

        static string Value(string option, string value) => Places.Contains(option) && value.Length <= MaxText && IsHarmless(value) ? value : Hidden;
    }

    // -phunter is an option with its value, so a short option must stand alone.
    private static bool IsOption(string word) => word.Length == 2 && word[0] == '-' && char.IsAsciiLetter(word[1])
        || word.Length is > 2 and <= 64 && word.StartsWith("--", StringComparison.Ordinal) && word.All(c => c is >= 'a' and <= 'z' or '-');

    // The unknown word is the reason for the decision. Some tokens have only small letters.
    private static bool IsWord(string word) => word.Length is > 0 and <= 32 && word[0] != '-' && word.All(c => c is >= 'a' and <= 'z' or '-') && IsHarmless(word);

    // Keys and paths of project files. A secret can also end like one, as in -phunter.cs or Password=hunter.cs.
    private static bool IsReference(string word) => Guid.TryParse(word, out _) || word == "." ||
        word.Length <= MaxText && !word.StartsWith('-') && !word.Contains('=') && !word.Contains("://", StringComparison.Ordinal)
        && ProjectFiles.Any(extension => word.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) && IsHarmless(word);

    /// <summary>Whether a word of the command or the policy can stand in a record or an answer.</summary>
    internal static bool IsHarmless(string text) =>
        !text.Any(char.IsControl) && !text.Contains(ShellScript.Hole) && Scanner.Value.Find(text).Count == 0;
}
