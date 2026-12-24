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
    // Programs that start another one, with their options in front of it: letters, then names. A colon marks an option whose
    // value can be the next word, and a question mark one whose value can only stand in the same word.
    private static readonly Dictionary<string, (string Letters, string[] Names)> Wrappers = new()
    {
        ["env"] = ("0iva:C:P:u:", ["argv0:", "chdir:", "debug", "ignore-environment", "null", "unset:"]),
        ["sudo"] = ("ABbEHiKkNnPSsC:D:g:h:p:R:r:T:t:u:",
        [
            "askpass", "background", "chdir:", "chroot:", "close-from:", "command-timeout:", "group:", "host:", "login", "no-update",
            "non-interactive", "preserve-env", "preserve-groups", "prompt:", "reset-timestamp", "role:", "set-home", "shell", "stdin",
            "type:", "user:"
        ]),
        ["doas"] = ("Lnsa:C:u:", []),
        ["command"] = ("p", []),
        ["builtin"] = ("", []),
        ["exec"] = ("cla:", []),
        ["nohup"] = ("", []),
        ["time"] = ("ahlpqvf:o:", ["append", "format:", "output:", "portability", "quiet", "verbose"]),
        ["nice"] = ("0123456789n:", ["adjustment:"]),
        ["ionice"] = ("tc:n:", ["class:", "classdata:", "ignore"]),
        ["timeout"] = Timeout,
        ["gtimeout"] = Timeout,
        ["stdbuf"] = ("e:i:o:", ["error:", "input:", "output:"]),
        ["setsid"] = ("cfw", ["ctty", "fork", "wait"]),
        ["caffeinate"] = ("dimsut:w:", []),
        ["xargs"] = ("0oprtxa:d:E:e?I:i?J:L:l?n:P:R:S:s:",
        [
            "arg-file:", "delimiter:", "eof", "exit", "interactive", "max-args:", "max-chars:", "max-lines", "max-procs:",
            "no-run-if-empty", "null", "open-tty", "process-slot-var:", "replace", "show-limits", "verbose"
        ]),
        ["node"] = ("C:r:",
        [
            "conditions:", "enable-source-maps", "env-file:", "import:", "inspect", "inspect-brk", "loader:", "no-deprecation",
            "no-warnings", "require:", "title:", "trace-deprecation", "trace-warnings", "use-system-ca"
        ]),
        ["winpty"] = ("X?", ["mouse", "showkey"]),
        ["start"] = ("",
        [
            "abovenormal", "affinity:", "b", "belownormal", "d:", "high", "i", "low", "machine:", "max", "min", "node:", "normal",
            "realtime", "separate", "shared", "w", "wait"
        ]),
        ["."] = ("", []),
        ["source"] = ("", [])
    };
    private static (string, string[]) Timeout => ("fpvk:s:", ["foreground", "kill-after:", "preserve-status", "signal:", "verbose"]);
    // These run text that they receive.
    private static readonly HashSet<string> Evaluators =
    [
        "eval", "iex", "invoke-expression", "icm", "invoke-command", "start-process", "saps", "start-job", "sajb"
    ];
    // The arguments of these are text, such as a search for uip or a message about it.
    private static readonly HashSet<string> TextCommands =
    [
        "echo", "printf", "basename", "dirname", "date", "stat", "true", "false", "grep", "egrep", "fgrep", "rg",
        "select-string", "sls", "write-output", "write-host", "write-error", "write-warning", "write-information", "write-verbose",
        "write-debug", "get-help"
    ];
    // The arguments of these are names, numbers or conditions.
    private static readonly HashSet<string> NameCommands =
    [
        "cat", "ls", "ll", "cd", "pushd", "pwd", "mkdir", "touch", "head", "tail", "wc", "which", "whereis", "type", "test", "[",
        "[[", "set", "unset", "sleep", "tee", "for", "select", "wait", "exit", "file", "realpath", "readlink", "diff",
        "get-command", "gcm", "get-content", "gc", "get-childitem", "gci", "dir", "set-location", "sl", "test-path", "out-null",
        "get-item", "gi", "split-path", "resolve-path", "where", "where-object", "?"
    ];
    // These only check something. The others can repeat an argument, at least in an error message.
    private static readonly HashSet<string> Checks = ["true", "false", "test", "[", "[[", "test-path"];
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    // Options of grep and rg that take the next word as their value.
    private static readonly HashSet<string> SearchValues =
    [
        "--after-context", "--before-context", "--context", "--devices", "--directories", "--encoding", "--exclude", "--exclude-dir",
        "--exclude-from", "--file", "--glob", "--iglob", "--include", "--max-columns", "--max-count", "--max-depth", "--regexp", "--sort",
        "--sortr", "--threads", "--type", "--type-not"
    ];
    private static readonly HashSet<string> SelectStringValues =
        ["-context", "-culture", "-encoding", "-exclude", "-include", "-inputobject", "-literalpath", "-path", "-pattern"];
    // These read their input as data too, but options or arguments of some of them can run a program.
    private static readonly HashSet<string> Readers =
    [
        "read", "jq", "yq", "sort", "uniq", "cut", "tr", "column", "fold", "nl", "paste", "comm", "cmp", "base64", "md5sum", "shasum",
        "sha256sum", "pbcopy", "xclip", "clip", "set-clipboard", "out-file", "set-content", "add-content", "tee-object", "out-string",
        "sort-object", "select-object", "measure-object", "format-table", "ft", "format-list", "fl", "convertfrom-json", "convertto-json"
    ];
    private static readonly HashSet<string> InertGit =
        ["add", "blame", "branch", "checkout", "commit", "diff", "log", "mv", "restore", "rm", "show", "status", "switch", "tag"];
    private static readonly HashSet<string> InertGitHub = ["pr", "issue", "release", "search"];
    private static readonly HashSet<string> InertPackageManager =
    [
        "add", "audit", "ci", "config", "i", "info", "install", "list", "ls", "outdated", "pack", "remove", "rm", "show", "uninstall",
        "up", "update", "upgrade", "view", "why"
    ];
    // Other package managers would look for a script with such a name.
    private static readonly HashSet<string> InertNpm = ["docs", "explain", "help", "search", "un"];
    // Options of package managers that take the next word as their value.
    private static readonly HashSet<string> PackageManagerValues =
    [
        "-p", "--package", "-w", "--workspace", "--prefix", "-C", "--dir", "--cwd", "-F", "--filter", "--registry", "--cache",
        "--loglevel", "--userconfig"
    ];
    private static readonly HashSet<string> PackageManagerFlags =
    [
        "-y", "--yes", "--no", "--no-install", "-q", "--quiet", "-s", "--silent", "--verbose", "--offline", "--prefer-offline",
        "--prefer-online", "--ignore-existing", "--bun", "-g", "--global", "-r", "--recursive", "--parallel", "--workspaces",
        "-ws", "--include-workspace-root", "--if-present"
    ];

    private readonly List<UipCall> _calls = [];
    // All commands, also those in the text for another shell.
    private readonly List<ShellCommand> _commands = [];
    // The variable that read fills if it gets no name.
    private const string Reply = "REPLY";
    // The variables that can hold text about uip, although no assignment names it.
    private readonly HashSet<string> _kept = new(StringComparer.Ordinal);
    // Whether error messages can reach another program. They can quote each argument of the command.
    private bool _errors;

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
        // A backslash escapes a character in one shell and separates folders in another. In '\nu\ip' the first one
        // belongs to an escape sequence and must stay.
        string plain = Quotes().Replace(text, "");
        return Named(plain) || Named(plain.Replace("\\", "", StringComparison.Ordinal)) ||
            Named(Inside().Replace(text, "")) || Named(Inside().Replace(plain, ""));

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
    [GeneratedRegex(@"(?i)(?:(?<![\w-])|(?<=(?<![\w-])(?:-[a-z\0]{1,8}){1,8})|(?<=[\\`](?:[abefnrtv]|c.|x[0-9a-f]{0,2}|u[0-9a-f]{0,8}|[0-7]{1,4})))uip(?:\.(?:cmd|exe|ps1|bat|js))?(?![\w/-]|\.\w)|@uipath[/\\]cli\b", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
    [GeneratedRegex("\\\\\\r?\\n|[$]?[\"'`^\u2018-\u201e]", RegexOptions.CultureInvariant)]
    private static partial Regex Quotes();
    // Quotes, escape characters and escaped line ends between the letters of the name.
    [GeneratedRegex("(?i)(?:(?<=u)(?>(?:\\\\\\r?\\n|[$]?[\"'`^\\\\\u2018-\u201e])+)(?=i)|(?<=i)(?>(?:\\\\\\r?\\n|[$]?[\"'`^\\\\\u2018-\u201e])+)(?=p))", RegexOptions.CultureInvariant)]
    private static partial Regex Inside();
    // Short options can stand together, and a long one can be cut as long as it stays clear.
    [GeneratedRegex(@"(?s)\A(?:-[0oprtx]*(?<kind>[IJi])(?<value>.*)|--r[a-z]*(?:=(?<value>.*))?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
    [GeneratedRegex(@"(?i)\A(?:[!+,]|\.\.|\[(?:bool|string|void|pscustomobject|ordered)\]|-(?:not|and|or|xor|is|isnot|as|join|f|[ci]?(?:eq|ne|[gl][te]|(?:not)?(?:like|match|contains|in)|replace|split)))\z", RegexOptions.CultureInvariant)]
    private static partial Regex Operator();
    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.CultureInvariant)]
    private static partial Regex Assignment();
    // 2>&1, |&, &> and 2> >(..). The readers notice a file for the error messages.
    [GeneratedRegex(@">\s*[&(]|&>|\|&", RegexOptions.CultureInvariant)]
    private static partial Regex Joined();
    // Only these characters mean the same to cmd.exe and to Bash. Quotes, comments and variables do not. In uip=x, cmd.exe calls uip.
    [GeneratedRegex(@"(?i)\A(?!.*\buip=)[\w\s./\\:@+&|<>~*?=,-]*\z", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex CmdText();
    [GeneratedRegex(@"(?i)\A@uipath[/\\]cli(?:@[^/\\]*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Package();
    [GeneratedRegex(@"(?i)@uipath[/\\]cli[/\\]", RegexOptions.CultureInvariant)]
    private static partial Regex PackageFolder();

    internal static UipCalls Find(string text, bool powerShell)
    {
        if (text.Length > MaxText) throw new UnreadableCommandException("it is longer than 256 Ki characters");
        var result = new UipCalls();
        result.ReadCommands(text, powerShell, 0);
        // An assignment can hand it on under another name.
        if (result._commands.Any(command => result.UsesKept(command) &&
            (command.Words.Count > 0 && !command.Reads || command.Assignments.Any(static text => text.Contains(Hole)))))
            throw new UnreadableCommandException("it passes text about uip in a variable to something that could run it");
        return result;
    }

    // Returns whether the text can print a mention of uip.
    private bool ReadCommands(string text, bool powerShell, int depth)
    {
        if (depth > MaxDepth) throw new UnreadableCommandException("it nests too many commands");
        var commands = ShellScript.Read(text, powerShell, out bool errors);
        _errors |= errors || Joined().IsMatch(text);
        _commands.AddRange(commands);
        foreach (var command in commands)
        {
            // Many programs start what a variable names, such as an editor or a pager.
            if (command.Assignments.Any(NamesUip)) throw new UnreadableCommandException("a variable names uip");
            Inspect(command, command.Words, depth, direct: true);
            command.Reads &= !command.Invokes;
            // The next command finds the last argument in $_.
            if (command.Words is [.., var last] && Mentions(last)) _kept.Add("_");
            for (var stage = command.Stage; stage != null; stage = stage.Outer)
            {
                if (!command.Reads) stage.Pipeline.LastUnknown = Math.Max(stage.Pipeline.LastUnknown, stage.Index);
                if (command.Fills is [.., Reply]) stage.Pipeline.Keepers.Add((stage.Index, command));
            }
        }
        // A command stands behind the substitutions inside it, so one pass follows the text to its last user. A variable can take
        // it to any command of the line.
        int known;
        do
        {
            known = _kept.Count;
            foreach (var command in commands)
            {
                bool uses = UsesKept(command);
                if (uses) _kept.Add("_");
                command.Prints |= uses && command.Repeats;
                if (uses || command.Prints) _kept.UnionWith(command.Fills);
                if (command.Prints) FollowText(command);
            }
        }
        while (_kept.Count > known);
        return commands.Any(command => command.Prints);
    }

    // Text that names uip may only reach commands that treat it as data.
    private static void FollowText(ShellCommand command)
    {
        // In a variable or a method call nobody knows what happens to it.
        bool unclear = command.Assigned || command.Expression && !command.Reads;
        for (var stage = command.Stage; stage != null; stage = stage.Outer)
        {
            unclear |= stage.Pipeline.LastUnknown > stage.Index;
            foreach (var (index, keeper) in stage.Pipeline.Keepers) keeper.Prints |= index > stage.Index;
        }
        if (command.User is { } user)
        {
            unclear |= !user.Reads;
            // The value that an if checks goes no further.
            user.Prints |= !user.Condition;
        }
        if (unclear) throw new UnreadableCommandException("it passes text about uip to something that could run it");
    }

    private bool UsesKept(ShellCommand command) => _kept.Count > 0 && command.Variables.Count > 0 &&
        (command.Variables.Contains("!") || _kept.Contains("!") || command.Variables.Overlaps(_kept));

    // The variables that a command of the shell fills with its input or its arguments.
    private static IReadOnlyList<string> FilledBy(string name, IReadOnlyList<string> words)
    {
        return name switch
        {
            "read" => [.. words.Skip(1).SelectMany(Names), Reply],
            "for" or "select" => [.. words.Skip(1).TakeWhile(static word => word != "in")],
            // For ksh and zsh, set -A fills an array.
            "set" => [.. words.SkipWhile(static word => word is not ("-A" or "+A")).Skip(1).Take(1), "@"],
            // The operator is =~, but in zsh a word that starts with an equals sign can be a path.
            "[[" when words.Any(static word => word is [_, '~']) => ["BASH_REMATCH", "MATCH", "match"],
            _ => []
        };

        // The name can follow the letter of an option, as in -ra and -raNAME, or stand in front of a prompt, as in NAME?text.
        static IEnumerable<string> Names(string word) => word.Contains(Hole) ? ["!"]
            : word is ['-', ..] ? Enumerable.Range(1, Math.Min(word.Length - 1, 8)).Select(start => word[start..]) : [word.Split('?')[0]];
    }

    // Values with operators between them, as in (Get-Command uip).Source or $null -eq $x. Without one, the second value holds
    // the arguments of a method or belongs to an assignment.
    private static bool IsPlain(IReadOnlyList<string> words)
    {
        bool value = false;
        foreach (string word in words)
        {
            bool symbol = Operator().IsMatch(word);
            if (value && !symbol) return false;
            value = !symbol;
        }
        return true;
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
        if (command.Expression || command.Condition)
        {
            OnlyCalls = false;
            command.Reads = command.Condition || IsPlain(words);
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
        else if (Wrappers.ContainsKey(name)) InspectWrapped(command, words, name, depth);
        else if (IsInert(name, words))
        {
            command.Reads = true;
            command.Repeats = !Checks.Contains(name);
            command.Fills = FilledBy(name, words);
            // Without a list, the loop takes the arguments of the shell.
            if (name is "for" or "select" && !words.Contains("in")) command.Variables.Add("@");
            command.Prints |= command.Input is { } input && Mentions(input) || words.Any(Mentions) && (_errors || PrintsArgument(name, words));
            if (name == "[[" && words.Any(Mentions)) _kept.UnionWith(command.Fills);
        }
        else
        {
            // The name has small letters only, which would hide a secret from the check.
            string shown = name.Length <= 64 && GuardRecord.IsHarmless(words[0]) ? name : "the program";
            if (name == "export" ? words.Any(NamesUip) : words.Any(Mentions))
                throw new UnreadableCommandException($"it is unclear what {shown} does with uip");
            RefuseMention(command, [], shown);
            command.Reads = command.Repeats = Readers.Contains(name);
            command.Fills = FilledBy(name, words);
            // They name a variable without the dollar sign.
            if (name is "export" or "declare" or "typeset") command.Variables.UnionWith(words.Skip(1));
        }
    }

    // Whether the output can repeat a mention of uip. Each word can be the name of a file, a label or a format. Only the text
    // of a search stays out.
    private static bool PrintsArgument(string name, IReadOnlyList<string> words)
    {
        if (Checks.Contains(name)) return false;
        // Letters: The short options with a value. Values: The same for long ones. Texts: The options with a text to search for.
        // Without one of these, the first words that are no option hold the text.
        var (letters, values, texts, places) = name switch
        {
            "git" => (words[1] == "commit" ? "" : "SG", [], ["-S", "-G", "--grep", "--author", "--committer"], 0),
            "gh" => (Letters, null, ["-S", "--search"], words[1] == "search" ? int.MaxValue : 0),
            "grep" or "egrep" or "fgrep" => ("ABCDdefm", SearchValues, ["-e", "--regexp"], 1),
            "rg" => ("ABCEMTdefgjmrt", SearchValues, ["-e", "--regexp"], 1),
            "select-string" or "sls" => (null, SelectStringValues, ["-pattern"], 1),
            _ => ((string?)"", (HashSet<string>?)[], (string[])[], 0)
        };
        var (shown, others) = (new List<string>(), new List<string>());
        bool ended = false;
        for (int i = 1; i < words.Count; i++)
        {
            string word = words[i];
            if (ended || word.Length < 2 || word[0] != '-')
            {
                others.Add(word);
                continue;
            }
            if (word == "--")
            {
                ended = true;
                continue;
            }
            // Several letters can share a dash. What follows the first one with a value is this value.
            bool cluster = letters != null && word[1] != '-';
            int end = cluster ? word.AsSpan(1).IndexOfAny(letters) + 2 : word.IndexOf(letters == null ? ':' : '=');
            string option = cluster ? end < 2 ? word : $"-{word[end - 1]}" : (end < 0 ? word : word[..end]).ToLowerInvariant();
            string? value = cluster ? end < 2 || end == word.Length ? null : word[end..] : end < 0 ? null : word[(end + 1)..];
            bool takesNext = value == null && i + 1 < words.Count && words[i + 1] is not ['-', _, ..] && (cluster ? end >= 2 : values?.Contains(option) != false);
            if (texts.Contains(option))
            {
                places = 0;
                if (value == null) i++;
                continue;
            }
            // The text comes from a file, or the next word can be either the text or the value of an option that is not known here.
            if (option is "-f" or "--file" || value == null && !takesNext && !cluster && others.Count == 0 && places == 1) places = 0;
            shown.Add(value ?? word);
            if (takesNext) shown.Add(words[++i]);
        }
        return shown.Concat(others.Skip(places)).Any(Mentions);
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
        if (words.Count < 3 || words[1].ToLowerInvariant() is not ("/c" or "/k") || !CmdText().IsMatch(text)) throw new UnreadableCommandException("cmd can run any text");
        // A backslash is part of a path there.
        command.Prints |= ReadCommands(text.Replace('\\', '/'), powerShell: false, depth + 1);
        RefuseMention(command, [], "a shell");
    }

    private void InspectFind(ShellCommand command, IReadOnlyList<string> words, int depth)
    {
        if (words.Skip(1).TakeWhile(word => word is not ['-' or '(' or '!', ..]).Any(IsCode))
            throw new UnreadableCommandException("it is unclear what find does with uip");
        // The input reaches all programs that it starts.
        bool? reads = null;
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
            command.Reads = false;
            Inspect(command, run, depth + 1, direct: false);
            reads = command.Reads && reads != false;
            i += run.Length;
        }
        command.Reads = reads == true;

        static bool Runs(string word) => word is "-exec" or "-execdir" or "-ok" or "-okdir";
    }

    private void InspectPackageRunner(ShellCommand command, IReadOnlyList<string> words, string name, int depth)
    {
        bool direct = name is "npx" or "bunx" or "pnpx";
        if (!direct)
        {
            // Behind another option the word could be the value of that option.
            string? first = words.Skip(1).SkipWhile(word => word is "-g" or "--global" or "-s" or "--silent").FirstOrDefault();
            if (first != null && (InertPackageManager.Contains(first) || name == "npm" && InertNpm.Contains(first) || name == "yarn" && first == "global"))
            {
                // A question for the version alone does not repeat the name.
                bool version = words is ["npm", "view" or "info" or "show", "@uipath/cli" or "@uipath/cli@latest", "version"];
                command.Prints |= words.Any(Mentions) && (_errors || !version);
                return;
            }
            if (words.Skip(1).FirstOrDefault(word => !word.StartsWith('-')) is "run" or "run-script")
            {
                RefuseMention(command, words, name);
                return;
            }
        }

        // Only an option of the runner itself holds a script. The same option behind the program belongs to the program.
        bool started = direct;
        int i = 1;
        for (; i < words.Count; i++)
        {
            string word = words[i];
            if (word == "--")
            {
                i++;
                break;
            }
            if (word is "-c" or "--call" or "--shell-mode" && i + 1 < words.Count)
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
            else if (word.StartsWith('-'))
            {
                if (word.Contains('=') || PackageManagerFlags.Contains(word)) continue;
                InspectRun(command, words, null, name, depth);
                return;
            }
            else if (started || word is not ("exec" or "x" or "dlx")) break;
            else started = true;
        }
        InspectRun(command, words, i, name, depth);
    }

    private void InspectWrapped(ShellCommand command, IReadOnlyList<string> words, string name, int depth)
    {
        if (name == "command" && words.Count > 1 && words[1] is "-v" or "-V")
        {
            command.Reads = true;
            command.Prints |= words.Any(Mentions);
            return;
        }
        InspectRun(command, words, CommandOf(words, name), name, depth);
    }

    /// <summary>The first word of the command that a wrapper starts, or null behind an option that this class does not know.</summary>
    private static int? CommandOf(IReadOnlyList<string> words, string name)
    {
        var (letters, names) = Wrappers[name];
        // start of Windows has a title in front and options with a slash. Git Bash needs two of them.
        bool slash = name == "start", ended = false;
        int i = slash && words.Count > 1 && words[1].Length == 0 ? 2 : 1;
        for (; i < words.Count; i++)
        {
            string word = words[i];
            if (name is "env" or "sudo" or "time" && Assignment().IsMatch(word)) continue;
            if (ended || !word.StartsWith(slash ? '/' : '-')) break;
            if (word == "--") ended = true;
            else if (slash || word.StartsWith("--", StringComparison.Ordinal))
            {
                if (!slash && word.Contains('=')) continue;
                string option = slash ? word.TrimStart('/').ToLowerInvariant() : word[2..];
                if (names.Contains(option + ":")) i++;
                else if (!names.Contains(option)) return null;
            }
            else if (word == "-" && name != "env") return null;
            else
            {
                for (int k = 1; k < word.Length; k++)
                {
                    int at = char.IsAsciiLetterOrDigit(word[k]) ? letters.IndexOf(word[k]) : -1;
                    if (at < 0) return null;
                    char kind = at + 1 < letters.Length ? letters[at + 1] : ' ';
                    if (kind == ':' && k == word.Length - 1) i++;
                    if (kind is ':' or '?') break;
                }
            }
        }
        if (name is not ("timeout" or "gtimeout")) return i;
        return i < words.Count && IsDuration(words[i]) ? i + 1 : null;
    }

    // Look at the command that another program starts. start is its first word, or null if that is unclear.
    private void InspectRun(ShellCommand command, IReadOnlyList<string> words, int? start, string name, int depth)
    {
        string[] run = start < words.Count ? [.. words.Skip(start.Value)] : [];
        string? program = run.Length > 0 ? BaseName(run[0]) : "";
        if (program == null) throw new UnreadableCommandException("the shell builds a command name at run time");
        bool uip = run.Length > 0 && IsUip(run[0]), inert = run.Length > 0 && IsInert(program, run);
        if (name == "xargs" && !uip && !inert) throw new UnreadableCommandException("xargs can run any text");
        // A script or a package can have the name of a program that only prints.
        if (!uip && (run.Length == 0 || name is "node" or "." or "source" || inert && PackageRunners.Contains(name)))
        {
            RefuseMention(command, words.Skip(1), name);
            return;
        }
        RefuseSkipped(words, start!.Value, name);
        Inspect(command, name == "xargs" ? Append(words.Take(start.Value).ToArray(), run) : run, depth + 1, direct: false);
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
