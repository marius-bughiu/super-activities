using System.Text.Json;

namespace Super.Cli.Guard;

/// <summary>What a command can do, from the least to the most harmful effect that the policy separates.</summary>
internal enum CommandClass { Local, Read, CredentialRead, TenantWrite, Publish, Destructive, Control }

/// <summary>
/// A resolved call. Class is null when the table does not hold the command. Rest has every other word of the call,
/// also the options in front of the command.
/// </summary>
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
        const string Open = "The shell completes the command at run time.";
        string path = "";
        // Options in front of the command and between its words.
        var options = new List<string>();
        int start = 0;
        for (int width; start < words.Length && (width = Width(words[start])) > 0; start += width)
            if (words.Skip(start).Take(width).Any(IsOpen)) return Result(null, 0, Open);
        start = Math.Min(start, words.Length);
        options.AddRange(words[..start]);
        words = words[start..];
        if (words.Length == 0 || words is ["--version" or "-v"]) return Result(CommandClass.Local, 0) with { IsHelp = true };
        // "uip orchestrator" is "uip or".
        if (_aliases.TryGetValue(words[0], out string? group)) words = [group, .. words[1..]];
        // Behind an option or an argument, --help could be a value. The command would then run.
        if (words[^1] is "--help" or "-h" && string.Join(' ', words[..^1]) is var topic && (topic.Length == 0 || Contains(topic)))
        {
            path = topic;
            return Result(CommandClass.Local, words.Length - 1) with { IsHelp = true };
        }

        for (int i = 0; i < words.Length; i++)
        {
            string word = words[i];
            if (IsOpen(word)) return Result(null, i, Open);
            if (word.StartsWith('-'))
            {
                // "login" and "rpa debug" are commands and groups at once. Their options end the search.
                if (_commands.TryGetValue(path, out var entry)) return Result(entry, i);
                int width = Width(word);
                if (width == 0) return Result(null, i, "Write the command first and its options after it.");
                // A value that the shell completes can bring the words of another command.
                if (width == 2 && i + 1 < words.Length && IsOpen(words[i + 1])) return Result(null, i, Open);
                options.AddRange(words.Skip(i).Take(width));
                i += width - 1;
                continue;
            }
            string next = Join(path, word);
            if (_groups.Contains(next)) path = next;
            else if (_commands.TryGetValue(next, out var kind))
            {
                path = next;
                return Result(kind, i + 1);
            }
            else if (_commands.TryGetValue(path, out var entry)) return Result(entry, i);
            else return Result(null, i, "The table of known commands does not hold it.");
        }
        return _commands.TryGetValue(path, out var last) ? Result(last, words.Length) : Result(null, words.Length, "It needs a subcommand.");

        ResolvedCommand Result(CommandClass? kind, int rest, string? problem = null) => new(path, kind, [.. options, .. words[rest..]], problem);
        static bool IsOpen(string word) => word.Contains(ShellScript.Hole);
    }

    // How many words an option in front of the command takes. None if it is not a known one.
    private static int Width(string word)
    {
        int equals = word.IndexOf('=');
        return Valued.Contains(equals < 0 ? word : word[..equals]) ? equals < 0 ? 2 : 1 : Flags.Contains(word) ? 1 : 0;
    }

    private static string Join(string path, string word) => path.Length == 0 ? word : path + " " + word;
}
