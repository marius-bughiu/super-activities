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

    // Options whose value names a place or a format. Everything else is hidden.
    private static readonly HashSet<string> Shown =
    [
        "--tenant", "--tenant-id", "--folder", "--folder-id", "--folder-key", "--folder-path", "--target-folder-key",
        "--target-folder-path", "--parent-folder-key", "--parent-folder-path", "--project-dir", "--project-path",
        "--solution-folder", "--output", "--log-level", "--limit", "--offset", "--version", "--package-version",
        "--release-key", "--job-key", "--process-key", "--queue-key", "--state"
    ];
    // Options without a value.
    private static readonly HashSet<string> Flags = ["--yes", "--force", "--all-folders", "--all-fields", "--dry-run", "--local", "--verbose"];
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
        string text = string.Join("; ", commands.Select(Describe));
        fields[Agent + "command"] = text.Length == 0 ? "(not readable)" : text.Length > MaxCommand ? text[..MaxCommand] : text;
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
        if (command.IsHelp) return text.Append(" --help").ToString();

        string? option = null;
        bool argument = false;
        foreach (string word in command.Rest)
        {
            text.Append(' ');
            string name = word.IndexOf('=') is > 0 and var equals ? word[..equals] : word;
            // A word behind an unknown option can always be its value, also when it starts with a dash.
            if (option == null ? IsOption(name) : Shown.Contains(name) || Flags.Contains(name))
            {
                text.Append(name);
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

        static string Value(string option, string value) => Shown.Contains(option) && IsHarmless(value) ? value : Hidden;
    }

    // -phunter is an option with its value, so a short option must stand alone.
    private static bool IsOption(string word) => word.Length == 2 && word[0] == '-' && char.IsAsciiLetter(word[1])
        || word.Length is > 2 and <= 64 && word.StartsWith("--", StringComparison.Ordinal) && word.All(c => c is >= 'a' and <= 'z' or '-');

    // The unknown word is the reason for the decision. Digits would make it look like a token.
    private static bool IsWord(string word) => word.Length <= 32 && word.All(c => c is >= 'a' and <= 'z' or '-');

    // Keys and paths of project files.
    private static bool IsReference(string word) => Guid.TryParse(word, out _) || word == "." ||
        ProjectFiles.Any(extension => word.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) && IsHarmless(word);

    private static bool IsHarmless(string text) =>
        !text.Any(char.IsControl) && !text.Contains(ShellScript.Hole) && Scanner.Value.Find(text).Count == 0;
}
