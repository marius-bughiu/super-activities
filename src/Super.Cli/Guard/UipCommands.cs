using System.Text.Json;

namespace Super.Cli.Guard;

/// <summary>What a command can do, from the least to the most harmful effect that the policy separates.</summary>
internal enum CommandClass { Local, Read, CredentialRead, TenantWrite, Publish, Destructive, Control }

/// <summary>A resolved call. Class is null when the table does not hold the command.</summary>
internal sealed record ResolvedCommand(string Path, CommandClass? Class, string[] Rest, string? Problem = null, bool IsHelp = false);

/// <summary>The commands of the UiPath CLI and their classes, from the embedded uip-commands.json.</summary>
internal sealed class UipCommands
{
    // Accepted in front of the command. Any other option there leaves the command unclear.
    private static readonly HashSet<string> Valued =
    [
        "--output", "--output-filter", "--log-level", "--log-file", "--profile",
        "--project-dir", "--studio-dir", "--robot-dir", "--timeout", "--policy-file", "--policy-file-type"
    ];
    private static readonly HashSet<string> Flags = ["--interactive", "--no-interactive", "--verbose"];

    private readonly Dictionary<string, CommandClass> _commands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);

    internal IReadOnlyDictionary<string, CommandClass> All => _commands;

    internal static UipCommands Load()
    {
        using var stream = typeof(UipCommands).Assembly.GetManifestResourceStream("uip-commands.json")!;
        using var json = JsonDocument.Parse(stream);
        var table = new UipCommands();
        foreach (var group in json.RootElement.GetProperty("classes").EnumerateObject())
        {
            var kind = Class(group.Name) ?? throw new InvalidDataException("The command table names an unknown class.");
            foreach (var item in group.Value.EnumerateArray())
            {
                string path = item.GetString()!;
                table._commands.Add(path, kind);
                for (int space = path.LastIndexOf(' '); space > 0; space = path.LastIndexOf(' ', space - 1))
                    if (!table._groups.Add(path[..space])) break;
            }
        }
        foreach (var alias in json.RootElement.GetProperty("aliases").EnumerateObject()) table._aliases.Add(alias.Name, alias.Value.GetString()!);
        return table;
    }

    internal static CommandClass? Class(string name)
    {
        foreach (var kind in Enum.GetValues<CommandClass>())
            if (Name(kind) == name) return kind;
        return null;
    }

    internal static string Name(CommandClass kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    internal bool Contains(string path) => _commands.ContainsKey(path) || _groups.Contains(path);

    internal ResolvedCommand Resolve(string[] words)
    {
        if (words.Length == 0 || words is ["--version" or "-v"]) return new("", CommandClass.Local, [], IsHelp: true);
        // "uip orchestrator" is "uip or".
        if (_aliases.TryGetValue(words[0], out string? group)) words = [group, .. words[1..]];
        // Behind an option or an argument, --help could be a value. The command would then run.
        if (words[^1] is "--help" or "-h" && string.Join(' ', words[..^1]) is var topic && (topic.Length == 0 || Contains(topic)))
            return new(topic, CommandClass.Local, [], IsHelp: true);

        string path = "";
        for (int i = 0; i < words.Length; i++)
        {
            string word = words[i];
            if (word.Contains(ShellScript.Hole)) return Unknown("The shell completes the command at run time.");
            if (word.StartsWith('-'))
            {
                // "login" and "rpa debug" are commands and groups at once. Their options end the search.
                if (_commands.TryGetValue(path, out var entry)) return new(path, entry, words[i..]);
                int equals = word.IndexOf('=');
                string name = equals < 0 ? word : word[..equals];
                if (Valued.Contains(name)) i += equals < 0 ? 1 : 0;
                else if (!Flags.Contains(word)) return Unknown("Write the command first and its options after it.");
                continue;
            }
            string next = Join(path, word);
            if (_groups.Contains(next)) path = next;
            else if (_commands.TryGetValue(next, out var kind)) return new(next, kind, words[(i + 1)..]);
            else if (_commands.TryGetValue(path, out var entry)) return new(path, entry, words[i..]);
            else return new(path, null, words[i..], "The table of known commands does not hold it.");
        }
        return _commands.TryGetValue(path, out var last) ? new(path, last, []) : Unknown("It needs a subcommand.");

        ResolvedCommand Unknown(string problem) => new(path, null, [], problem);
    }

    private static string Join(string path, string word) => path.Length == 0 ? word : path + " " + word;
}
