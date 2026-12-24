using System.Text.RegularExpressions;

namespace Super.Cli.Guard;

/// <summary>The arguments of one call of the UiPath CLI. Bare means that nothing surrounds the plain name uip.</summary>
internal sealed record UipCall(string[] Arguments, bool Bare, IReadOnlyList<string> Assignments);

/// <summary>Finds the calls of the UiPath CLI in one command line, also behind wrappers and nested shells.</summary>
internal sealed partial class UipCalls
{
    private const char Hole = ShellScript.Hole;
    private const int MaxDepth = 16;
    // Reading a longer line could outlast the timeout of the hook, after which some agents run the command.
    private const int MaxText = 256 * 1024;

    private static readonly HashSet<string> Shells = ["sh", "bash", "zsh", "dash", "ksh", "ash"];
    private static readonly HashSet<string> PowerShells = ["pwsh", "powershell"];
    private static readonly HashSet<string> PackageRunners = ["npx", "bunx", "pnpx", "npm", "pnpm", "yarn", "bun"];
    private static readonly HashSet<string> Wrappers =
    [
        "env", "sudo", "doas", "command", "builtin", "exec", "nohup", "time", "nice", "ionice", "timeout", "gtimeout",
        "stdbuf", "setsid", "caffeinate", "xargs", "node", "winpty", "start", "return", ".", "source"
    ];
    // These run text that they receive.
    private static readonly HashSet<string> Evaluators =
    [
        "eval", "iex", "invoke-expression", "icm", "invoke-command", "start-process", "saps", "start-job", "sajb"
    ];
    // The arguments of these are text, such as a search for uip or a message about it.
    private static readonly HashSet<string> TextCommands =
    [
        "echo", "printf", "basename", "dirname", "date", "stat", "true", "false", "grep", "egrep", "fgrep", "rg",
        "select-string", "sls", "write-output", "write-host", "get-help"
    ];
    // The arguments of these are names, numbers or conditions.
    private static readonly HashSet<string> NameCommands =
    [
        "cat", "ls", "ll", "cd", "pushd", "pwd", "mkdir", "touch", "head", "tail", "wc", "which", "whereis", "type", "test", "[",
        "[[", "set", "unset", "sleep", "tee", "for", "select", "wait", "exit", "file", "realpath", "readlink", "diff",
        "get-command", "gcm", "get-content", "gc", "get-childitem", "gci", "dir", "set-location", "sl", "test-path", "out-null"
    ];
    // These print their arguments or a path that ends like one of them. The others print what is in a file, or nothing.
    // Get-Command returns an object, and a script mostly checks only whether there is one.
    private static readonly HashSet<string> Printers =
    [
        "echo", "printf", "basename", "dirname", "date", "stat", "ls", "ll", "get-childitem", "gci", "dir", "write-output", "write-host",
        "which", "whereis", "type", "realpath", "readlink", "file"
    ];
    // These read their input as data too, but options or arguments of some of them can run a program.
    private static readonly HashSet<string> Readers =
    [
        "read", "jq", "yq", "sort", "uniq", "cut", "tr", "column", "fold", "nl", "paste", "comm", "cmp", "base64", "md5sum", "shasum",
        "sha256sum", "pbcopy", "xclip", "clip", "set-clipboard", "out-file", "set-content", "add-content", "tee-object", "out-string",
        "sort-object", "select-object", "measure-object", "format-table", "format-list", "convertfrom-json", "convertto-json"
    ];
    private static readonly HashSet<string> InertGit =
        ["add", "blame", "branch", "checkout", "commit", "diff", "log", "mv", "restore", "rm", "show", "status", "switch", "tag"];
    private static readonly HashSet<string> InertGitHub = ["pr", "issue", "release", "search"];
    private static readonly HashSet<string> InertPackageManager =
    [
        "add", "audit", "ci", "config", "i", "info", "install", "list", "ls", "outdated", "pack", "remove", "show", "uninstall",
        "update", "view", "why"
    ];
    // Options of package managers that take the next word as their value.
    private static readonly HashSet<string> PackageManagerValues =
    [
        "-p", "--package", "-w", "--workspace", "--prefix", "-C", "--dir", "--cwd", "-F", "--filter", "--registry", "--cache",
        "--loglevel", "--userconfig"
    ];

    private readonly List<UipCall> _calls = [];

    /// <summary>True when the line holds nothing but bare calls of uip.</summary>
    internal bool OnlyCalls { get; private set; } = true;
    internal IReadOnlyList<UipCall> Calls => _calls;
    /// <summary>The commands that treat their arguments as data.</summary>
    internal static IEnumerable<string> DataCommands => TextCommands.Concat(NameCommands);

    /// <summary>
    /// Whether the text names the UiPath CLI. Quotes and escape characters inside the name do not hide it.
    /// Text that a variable or an encoding builds at run time is out of reach.
    /// </summary>
    internal static bool Mentions(string text)
    {
        if (Named(text)) return true;
        if (text.AsSpan().IndexOfAny("\"'\\`^\u2018\u2019\u201a\u201b\u201c\u201d\u201e") < 0) return false;
        // A backslash escapes a character in one shell and separates folders in another.
        string plain = Quotes().Replace(text, "");
        return Named(plain) || Named(plain.Replace("\\", "", StringComparison.Ordinal));

        // A dash joins words, as in my-uip. In ${X-uip} it starts a default value, and $- is a variable.
        static bool Named(string text) => text.Contains("uip", StringComparison.OrdinalIgnoreCase) && (Name().IsMatch(text) ||
            (text.Contains("${", StringComparison.Ordinal) || text.Contains("$-", StringComparison.Ordinal)) && AfterDash().IsMatch(text));
    }

    /// <summary>
    /// Whether a name, a number or a condition mentions uip and could be more than that. Several shells run the substitution
    /// in [[ 0 -eq 'x[$(uip)]' ]], whereis passes its arguments to a shell, and a file name can be a program for the reader
    /// of a list.
    /// </summary>
    internal static bool IsCode(string word) =>
        word.Any(static c => !char.IsLetterOrDigit(c) && c != Hole && !"_.:@~+=*?/\\-".Contains(c)) && Mentions(word);

    // printf of zsh calculates the value of a number.
    [GeneratedRegex(@"%[-+ #0-9.]*[^-+ #0-9.sbqc%]", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
    [GeneratedRegex(@"\A(?:NR *== *[0-9]+ *)?\{ *print(?: +\$(?:[0-9]+|NF)(?: *, *\$(?:[0-9]+|NF))*)? *\}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Print();
    // Other flags of a replacement run its result or write it to a file.
    [GeneratedRegex(@"\A(?:(?:[0-9]+|\$)(?:,(?:[0-9]+|\$))?[pdq]|s([/|#,:@])(?:(?!\1)[^\\\n\0]|\\[^\n\0])*\1(?:(?!\1)[^\\\n\0]|\\[^\n\0])*\1[gIip0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Replacement();
    [GeneratedRegex(@"(?i)(?<=-)uip\b", RegexOptions.CultureInvariant)]
    private static partial Regex AfterDash();
    // A short option can hold its value, as in -c'uip rpa publish'. The word then starts with -cuip. For env -S the value
    // can start with an option again. The shell can complete the letters at run time. The n in 'cd x\nuip rpa publish' is
    // part of an escape sequence, which printf or the next program reads as the end of the line.
    [GeneratedRegex(@"(?i)(?:(?<![\w-])|(?<=(?<![\w-])(?:-[a-z\0]{1,8}){1,8})|(?<=[\\`](?:[abefnrtv]|c.|x[0-9a-f]{1,2}|u[0-9a-f]{1,8}|[0-7]{1,4})))uip(?:\.(?:cmd|exe|ps1|bat|js))?(?![\w/-]|\.\w)|@uipath[/\\]cli\b", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
    [GeneratedRegex("\\\\\\r?\\n|[$]?[\"'`^\u2018-\u201e]", RegexOptions.CultureInvariant)]
    private static partial Regex Quotes();
    // Short options can stand together, and a long one can be cut as long as it stays clear.
    [GeneratedRegex(@"(?s)\A(?:-[0oprtx]*(?<kind>[IJi])(?<value>.*)|--r[a-z]*(?:=(?<value>.*))?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
    [GeneratedRegex(@"(?i)\A@uipath[/\\]cli(?:@[^/\\]*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Package();
    [GeneratedRegex(@"(?i)@uipath[/\\]cli[/\\]", RegexOptions.CultureInvariant)]
    private static partial Regex PackageFolder();

    internal static UipCalls Find(string text, bool powerShell)
    {
        if (text.Length > MaxText) throw new UnreadableCommandException("it is longer than 256 Ki characters");
        var result = new UipCalls();
        result.ReadCommands(text, powerShell, 0);
        return result;
    }

    // Returns whether the text can print a mention of uip.
    private bool ReadCommands(string text, bool powerShell, int depth)
    {
        if (depth > MaxDepth) throw new UnreadableCommandException("it nests too many commands");
        var commands = ShellScript.Read(text, powerShell);
        foreach (var command in commands)
        {
            // Many programs start what a variable names, such as an editor or a pager.
            if (command.Assignments.Any(NamesUip)) throw new UnreadableCommandException("a variable names uip");
            Inspect(command, command.Words, depth, direct: true);
            for (var stage = command.Stage; stage != null; stage = stage.Outer)
            {
                stage.Pipeline.Last = Math.Max(stage.Pipeline.Last, stage.Index);
                if (!command.Reads) stage.Pipeline.LastUnknown = Math.Max(stage.Pipeline.LastUnknown, stage.Index);
            }
        }
        // A command stands behind the substitutions inside it, so one pass follows the text to its last user.
        foreach (var command in commands.Where(command => command.Prints)) FollowText(command);
        return commands.Any(command => command.Prints);
    }

    // Text that names uip may only reach commands that treat it as data.
    private static void FollowText(ShellCommand command)
    {
        // A value has to end in a pipe. In a variable or a method call nobody knows what happens to it.
        bool unclear = command.Assigned || command.Expression && (command.Words.Count > 1 || command.Stage.Pipeline.Last <= command.Stage.Index);
        for (var stage = command.Stage; stage != null; stage = stage.Outer) unclear |= stage.Pipeline.LastUnknown > stage.Index;
        if (command.User is { } user)
        {
            unclear |= !(user.Reads || user.Expression);
            user.Prints = true;
        }
        if (unclear) throw new UnreadableCommandException("it passes text about uip to something that could run it");
    }

    // A variable may be called uip. What it holds counts, except in PATH, which only lists folders.
    private static bool NamesUip(string word)
    {
        int equals = word.IndexOf('=');
        string name = equals > 0 ? word[..equals].TrimEnd('+') : "";
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return Mentions(word);
        return name != "PATH" && Mentions(word[(equals + 1)..]);
    }

    private void Inspect(ShellCommand command, IReadOnlyList<string> words, int depth, bool direct)
    {
        if (depth > MaxDepth) throw new UnreadableCommandException("it nests too many commands");
        if (words.Count == 0)
        {
            OnlyCalls = false;
            RefuseMention(command, words, "a group of commands");
            return;
        }
        if (command.Expression)
        {
            OnlyCalls = false;
            command.Prints = words.Any(Mentions);
            return;
        }

        string? name = BaseName(words[0]);
        if (IsUip(words[0]))
        {
            bool bare = direct && depth == 0 && words[0] == "uip" && command is { Redirected: false, Assigned: false, Assignments.Count: 0 };
            OnlyCalls &= bare;
            command.Reads = true;
            _calls.Add(new(words.Skip(1).ToArray(), bare, command.Assignments));
            return;
        }

        OnlyCalls = false;
        if (name == null) throw new UnreadableCommandException("the shell builds a command name at run time");
        if (Shells.Contains(name)) InspectShell(command, words, depth);
        else if (PowerShells.Contains(name)) InspectPowerShell(command, words, depth);
        else if (name == "cmd") InspectCmd(command, words, depth);
        else if (Evaluators.Contains(name))
        {
            string text = string.Join(' ', words.Skip(1));
            if (name != "eval" || text.Contains(Hole)) throw new UnreadableCommandException($"{name} can run any text");
            command.Prints |= ReadCommands(text, powerShell: false, depth + 1);
            RefuseMention(command, [], name);
        }
        else if (name == "find") InspectFind(command, words, depth);
        else if (PackageRunners.Contains(name)) InspectPackageRunner(command, words, name, depth);
        else if (Wrappers.Contains(name)) InspectWrapped(command, words, name, depth);
        else if (IsInert(name, words))
        {
            command.Reads = true;
            command.Prints |= command.Input is { } input && Mentions(input) ||
                (Printers.Contains(name) || PrintsOption(name, words)) && words.Any(Mentions);
        }
        else
        {
            if (name == "export" ? words.Any(NamesUip) : words.Any(Mentions))
                throw new UnreadableCommandException($"it is unclear what {name} does with uip");
            RefuseMention(command, [], name);
            command.Reads = Readers.Contains(name);
        }
    }

    // These options hold a format, a label or a separator, so the program prints their text too.
    private static bool PrintsOption(string name, IReadOnlyList<string> words)
    {
        return name switch
        {
            "git" => Has("--format", "--pretty"),
            "gh" => Has("--template", "--jq") || HasShort("tq"),
            "grep" or "egrep" or "fgrep" => Has("--label"),
            "awk" or "sed" => true,
            "rg" => Has("--replace", "--context-separator", "--field-") || HasShort("r"),
            _ => false
        };

        bool Has(params string[] options) => words.Any(word => options.Any(option => word.StartsWith(option, StringComparison.Ordinal)));
        // One dash can stand in front of several of them.
        bool HasShort(string letters) => words.Any(word => word.Length > 1 && word[0] == '-' && word[1] != '-' && word.AsSpan().IndexOfAny(letters) > 0);
    }

    private static void RefuseMention(ShellCommand command, IEnumerable<string> words, string name)
    {
        if (words.Any(Mentions) || command.Input is { } input && Mentions(input))
            throw new UnreadableCommandException($"it is unclear what {name} does with uip");
    }

    private static bool IsInert(string name, IReadOnlyList<string> words) => name switch
    {
        // Git runs programs from settings, aliases and a few other subcommands.
        "git" => words.Count > 1 && InertGit.Contains(words[1]),
        "gh" => words.Count > 1 && InertGitHub.Contains(words[1]),
        // It can write into a variable that another program runs.
        "printf" => (words.Count < 2 || !words[1].StartsWith("-v", StringComparison.Ordinal)) && !(words.Any(IsCode) && words.Any(Number().IsMatch)),
        "rg" => !words.Any(word => word.StartsWith("--pre", StringComparison.Ordinal) || word.Contains(Hole)),
        // Both can start programs, but not with a plain print or a plain replacement.
        "awk" => words.Count is 2 or 3 && (words.Count == 2 || words[1] is ['-', 'F', _, ..] && !words[1].Contains(Hole)) && Print().IsMatch(words[^1]),
        "sed" => words.Count > 1 && words.Skip(1).SkipLast(1).All(static word => word is "-n" or "-E" or "-r" or "-e") && Replacement().IsMatch(words[^1]),
        _ => TextCommands.Contains(name) || NameCommands.Contains(name) && !words.Any(IsCode)
    };

    private void InspectShell(ShellCommand command, IReadOnlyList<string> words, int depth)
    {
        for (int i = 1; i < words.Count; i++)
        {
            string word = words[i];
            if (word.StartsWith("--", StringComparison.Ordinal)) continue;
            // -c can share its dash with other flags, as in -lc.
            if (word.Length > 1 && word[0] is '-' or '+')
            {
                if (word.Contains('s')) break;
                if (!word.Contains('c')) continue;
                if (i + 1 >= words.Count || words[i + 1].Contains(Hole)) break;
                command.Prints |= ReadCommands(words[i + 1], powerShell: false, depth + 1);
                RefuseMention(command, words.Skip(i + 2), "a shell argument");
                return;
            }
            if (word.Contains(Hole)) break;
            RefuseMention(command, words.Skip(i), "a script");
            return;
        }
        throw new UnreadableCommandException("a shell can run any text");
    }

    private void InspectPowerShell(ShellCommand command, IReadOnlyList<string> words, int depth)
    {
        for (int i = 1; i < words.Count; i++)
        {
            string word = words[i].ToLowerInvariant();
            if (word is "-command" or "-c")
            {
                string text = string.Join(' ', words.Skip(i + 1));
                if (text.Length == 0 || text == "-" || text.Contains(Hole)) break;
                command.Prints |= ReadCommands(text, powerShell: true, depth + 1);
                RefuseMention(command, [], "a shell");
                return;
            }
            if (word is "-file" or "-f" && i + 1 < words.Count && !words[i + 1].Contains(Hole))
            {
                RefuseMention(command, words.Skip(i + 1), "a script");
                return;
            }
            if (word is not ("-noprofile" or "-nologo" or "-noninteractive" or "-nop")) break;
        }
        throw new UnreadableCommandException("a shell can run any text");
    }

    private void InspectCmd(ShellCommand command, IReadOnlyList<string> words, int depth)
    {
        string text = string.Join(' ', words.Skip(2));
        // cmd.exe has its own rules for these characters.
        if (words.Count < 3 || words[1].ToLowerInvariant() is not ("/c" or "/k") || text.Contains(Hole) || text.AsSpan().IndexOfAny("^%\"!") >= 0)
            throw new UnreadableCommandException("cmd can run any text");
        // A backslash is part of a path there.
        command.Prints |= ReadCommands(text.Replace('\\', '/'), powerShell: false, depth + 1);
        RefuseMention(command, [], "a shell");
    }

    private void InspectFind(ShellCommand command, IReadOnlyList<string> words, int depth)
    {
        if (words.Skip(1).TakeWhile(word => word is not ['-' or '(' or '!', ..]).Any(IsCode))
            throw new UnreadableCommandException("it is unclear what find does with uip");
        for (int i = 1; i < words.Count; i++)
        {
            if (!Runs(words[i]))
            {
                // It prints the names that it finds, the folders where it starts and the text of some options.
                command.Prints |= Mentions(words[i]);
                continue;
            }
            var run = words.Skip(i + 1).TakeWhile(word => word is not (";" or "+")).Append(Hole.ToString()).ToArray();
            // An option of the same name inside is an argument of that program, unless the shell puts the end in front of it.
            if (run.Any(Runs) && run.SkipLast(1).Any(word => word.Contains(Hole)))
                throw new UnreadableCommandException("the shell completes the command at run time");
            Inspect(command, run, depth + 1, direct: false);
            i += run.Length;
        }

        static bool Runs(string word) => word is "-exec" or "-execdir" or "-ok" or "-okdir";
    }

    private void InspectPackageRunner(ShellCommand command, IReadOnlyList<string> words, string name, int depth)
    {
        bool direct = name is "npx" or "bunx" or "pnpx";
        if (!direct)
        {
            // Behind another option the word could be the value of that option.
            string? first = words.Skip(1).SkipWhile(word => word is "-g" or "--global" or "-s" or "--silent").FirstOrDefault();
            if (first != null && InertPackageManager.Contains(first)) return;
            if (words.Skip(1).FirstOrDefault(word => !word.StartsWith('-')) is "run" or "run-script")
            {
                RefuseMention(command, words, name);
                return;
            }
        }

        // Only an option of the runner itself holds a script. The same option behind the program belongs to the program.
        bool started = direct;
        for (int i = 1; i < words.Count - 1 && words[i] != "--"; i++)
        {
            string word = words[i];
            if (word is "-c" or "--call" or "--shell-mode")
            {
                // npm takes one word. The others pass the whole rest to a shell.
                bool npm = name is "npx" or "npm";
                string text = npm ? words[i + 1] : string.Join(' ', words.Skip(i + 1));
                if (text.Contains(Hole)) throw new UnreadableCommandException("a shell can run any text");
                command.Prints |= ReadCommands(text, powerShell: false, depth + 1);
                RefuseSkipped(words, i, name);
                RefuseMention(command, npm ? words.Skip(i + 2) : [], name);
                return;
            }
            if (PackageManagerValues.Contains(word)) i++;
            else if (!word.StartsWith('-'))
            {
                if (started || word is not ("exec" or "x" or "dlx")) break;
                started = true;
            }
        }
        InspectWrapped(command, words, name, depth);
    }

    // Take the first word that looks like a command. Options of a wrapper can have a value, so
    // look further when that word is unknown or could be such a value.
    private void InspectWrapped(ShellCommand command, IReadOnlyList<string> words, string name, int depth)
    {
        if (name == "command" && words.Count > 1 && words[1] is "-v" or "-V")
        {
            command.Reads = true;
            command.Prints |= words.Any(Mentions);
            return;
        }
        int first = 1;
        while (first < words.Count && (words[first].StartsWith('-') || words[first].Contains('=') || IsDuration(words[first]))) first++;
        bool value = first < words.Count && words[first - 1].StartsWith('-');
        for (int i = first; i < words.Count; i++)
        {
            if (IsPackageOption(words, i)) continue;
            string? candidate = BaseName(words[i]);
            if (candidate == null && i == first) throw new UnreadableCommandException("the shell builds a command name at run time");
            bool certain = i == first && !value && candidate != null;
            bool known = IsUip(words[i]) || candidate != null && (Shells.Contains(candidate) || PowerShells.Contains(candidate) ||
                Evaluators.Contains(candidate) || Wrappers.Contains(candidate) || PackageRunners.Contains(candidate) || candidate == "cmd") ||
                certain && candidate == "find";
            if (!known && !(certain && IsInert(candidate!, words.Skip(i).ToArray()))) continue;
            RefuseSkipped(words, i, name);
            var run = words.Skip(i).ToArray();
            if (name == "xargs")
            {
                if (known && !IsUip(words[i])) break;
                run = Append(words.Take(i).ToArray(), run);
            }
            Inspect(command, run, depth + 1, direct: false);
            return;
        }
        if (name == "xargs") throw new UnreadableCommandException("xargs can run any text");
        if (words.Take(first).Skip(1).Any(NamesUip)) throw new UnreadableCommandException($"it is unclear what {name} does with uip");
        RefuseMention(command, words.Skip(first), name);
    }

    private static bool IsPackageOption(IReadOnlyList<string> words, int index) =>
        words[index - 1] is "-p" or "--package" && IsPackage(words[index]) ||
        words[index].StartsWith("--package=", StringComparison.Ordinal) && IsPackage(words[index]["--package=".Length..]);

    // The words between a wrapper and its command set variables and options.
    private static void RefuseSkipped(IReadOnlyList<string> words, int end, string name)
    {
        for (int i = 1; i < end; i++)
            if (NamesUip(words[i]) && !IsPackageOption(words, i)) throw new UnreadableCommandException($"it is unclear what {name} does with uip");
    }

    // xargs puts words that it reads from another program in place of a marker. Without one in the command they go to the end.
    private static string[] Append(string[] options, string[] run)
    {
        if (options.Any(static option => option.Contains(Hole))) throw new UnreadableCommandException("the shell completes the options of xargs at run time");
        string? marker = null;
        for (int i = 0; i < options.Length; i++)
        {
            if (Marker().Match(options[i]) is not { Success: true, Groups: var found }) continue;
            marker = found["value"].Length > 0 ? found["value"].Value
                : found["kind"].Value is "I" or "J" && i + 1 < options.Length ? options[i + 1] : "{}";
        }
        string hole = Hole.ToString();
        return string.IsNullOrEmpty(marker) || !run.Any(word => word.Contains(marker, StringComparison.Ordinal)) ? [.. run, hole]
            : [.. run.Select(word => word.Replace(marker, hole, StringComparison.Ordinal))];
    }

    private static bool IsDuration(string word) => word.Length > 0 && char.IsAsciiDigit(word[0]) && word.All(c => char.IsAsciiDigit(c) || "smhd.".Contains(c));

    private static bool IsUip(string word) => BaseName(word) == "uip" || IsPackage(word);

    // Its name in npm, or a script in its folder.
    private static bool IsPackage(string word) => Package().IsMatch(word) || word.EndsWith("js", StringComparison.OrdinalIgnoreCase) &&
        Path.GetExtension(word).ToLowerInvariant() is ".js" or ".cjs" or ".mjs" && PackageFolder().IsMatch(word);

    // The program without folder and extension, or null when the shell completes the name at run time.
    private static string? BaseName(string word)
    {
        string name = word[(word.AsSpan().LastIndexOfAny('/', '\\') + 1)..].ToLowerInvariant();
        foreach (string extension in (ReadOnlySpan<string>)[".exe", ".cmd", ".bat", ".ps1"])
            if (name.EndsWith(extension, StringComparison.Ordinal)) name = name[..^4];
        return name.Contains(Hole) || name.Length == 0 && word.Length > 0 ? null : name;
    }
}
