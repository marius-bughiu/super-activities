using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Governance.Activities;

// SUPER-AI-006. A coding agent that runs without any question, and no annotation that says why.
internal static class CodingAgents
{
    // From the command line references of the vendors, December 2026. Each row has the agent, its npm package and the options.
    // https://code.claude.com/docs/en/cli-reference
    // https://developers.openai.com/codex/cli/reference
    // https://geminicli.com/docs/cli/cli-reference/
    // https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-programmatic-reference
    // https://cursor.com/docs/cli/reference/parameters
    private static readonly (string Name, Regex Program, Regex Option)[] Agents =
    [
        Agent("Claude Code", "claude", "@anthropic-ai/claude-code", "--dangerously-skip-permissions|--permission-mode[ =]bypassPermissions"),
        Agent("Codex", "codex", "@openai/codex", "--dangerously-bypass-approvals-and-sandbox|--yolo|(?:--sandbox[ =]|-s ?)danger-full-access"),
        Agent("Gemini CLI", "gemini", "@google/gemini-cli", "--yolo|-y|--approval-mode[ =]yolo"),
        Agent("GitHub Copilot CLI", "copilot", "@github/copilot", "--allow-all|--allow-all-tools|--yolo"),
        Agent("Cursor CLI", "cursor-agent", null, "--force|-f|--yolo"),
    ];

    // What an option of a shell looks like. The command stands behind the first group. The second one is for common options with a value.
    // cmd and PowerShell run the rest of the line, the others only the next word.
    private static readonly (string[] Programs, bool RunsLine, Regex Option)[] Shells =
    [
        (["cmd"], true, Pattern(@"\A/(?:(?<command>[ck])|[a-z](?::\w+)?)\z", RegexOptions.IgnoreCase)),
        (["powershell", "pwsh"], true, Pattern(@"\A[-/](?:(?<command>c(?:ommand)?)|(?<value>(?:e[px]|w|v)[a-z]*)|[a-z]+)\z", RegexOptions.IgnoreCase)),
        (["bash", "sh", "zsh"], false, Pattern(@"\A[-+](?:(?<command>[a-z]*c)|(?<value>[a-z]*o)|[-a-zA-Z]+)\z")),
    ];
    // A shell can start another one.
    private const int MaxDepth = 5;

    // The end of a command, or one word. The shells agree on most signs. Quotes hold a word together, and so do @" and "@ around
    // a PowerShell text with several lines. Comments and the sign that continues a line belong to no word.
    private static readonly Regex Part = Pattern(
        @"<#.*?(?:#>|\z)|#[^\n]*|[`\\^]\r?\n|(?<end>[\n;|&(){}]|\+?=(?=\s))|(?>" +
        """@(?<quote>["'])[^\S\n]*\n(?<text>.*?)(?:\n\k<quote>@|\z)|"(?<text>(?:[^"`\\]+|""|[`\\]"?)*)"?|'(?<text>[^']*)'?|(?<text>[^\s;|&(){}"'@]+|@))+""",
        RegexOptions.Singleline);
    private static readonly Regex EscapedQuote = Pattern("[`\\\\\"]\"");

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var activity in scan.Activities)
        {
            if (!string.IsNullOrWhiteSpace(activity.AnnotationText))
                continue;
            string type = AnalyzerModels.TypeName(activity);
            // The code of a Python script is no command line.
            var inputs = DynamicCommands.Inputs.Where(input => input.Type == type && !input.Names.Contains("Code"))
                .Select(input => WorkflowScan.Member(activity, input.Names)).ToArray();
            var starts = inputs switch
            {
                [{ } script] => [(null, Values(script), true)],
                [{ } program, { } arguments] => [(Values(program), Values(arguments), false)],
                _ => scan.ReadCode(activity) is { } code ? ProcessCode.Starts(code) : [],
            };
            var member = inputs.LastOrDefault() ?? WorkflowScan.Member(activity, "Code");
            foreach (var (name, option) in starts.SelectMany(start => Find(start.Program, start.Text, start.Script)).DistinctBy(found => found.Name))
                yield return new($"starts {name} with {option}, so it acts without asking. No annotation gives the reason.", activity, member?.Model);

            IEnumerable<Expression> Values(ActivityMember input) => scan.TraceBefore(activity, input.Model);
        }
    }

    // A program and its arguments make one command line. Without a separate program, the text starts with one.
    private static IEnumerable<(string Name, string Option)> Find(IEnumerable<Expression>? program, IEnumerable<Expression> text, bool script)
    {
        string[] lines = Texts(text), programs = program is null ? [] : Texts(program);
        // Several values of both can come from different branches. Nothing shows which of them belong together.
        if (programs.Length > 1 && lines.Length > 1)
            yield break;
        foreach (string line in program is null ? lines : programs.SelectMany(name => lines.Select(arguments => $"\"{name.Trim('"')}\" {arguments}")))
        {
            var commands = Commands(line).ToList();
            // cmd and PowerShell run what follows a sign such as &. Any other program gets all words as its arguments.
            if (!script && commands.Count > 0 && InShell(commands[0]) is not { RunsLine: true })
                commands = [commands.SelectMany(words => words).ToList()];
            foreach (var found in commands.SelectMany(words => Find(words, 0)))
                yield return found;
        }
    }

    // The texts that the values can be. An unknown one counts as an empty text.
    private static string[] Texts(IEnumerable<Expression> values) => values.SelectMany(value =>
    {
        var texts = value.Literals.Where(literal => literal.IsValue).ToArray();
        return texts.Select(literal => literal.Text).Concat(value.IsDynamic && !texts.Any(literal => literal.Dynamic) ? [""] : []);
    }).Distinct().Take(10).ToArray();

    // The words of each command in a script.
    private static IEnumerable<List<string>> Commands(string script)
    {
        var words = new List<string>();
        for (var part = Part.Match(script); part.Success; part = part.NextMatch())
            if (part.Groups["text"].Success)
                words.Add(EscapedQuote.Replace(string.Concat<Capture>(part.Groups["text"].Captures), "\""));
            else if (part.Groups["end"].Success && words.Count > 0)
            {
                yield return words;
                words = [];
            }
        if (words.Count > 0)
            yield return words;
    }

    // The agent that a command starts without questions, also through a shell or a package launcher.
    private static IEnumerable<(string Name, string Option)> Find(List<string> words, int depth)
    {
        // A single word in a shell is a script in quotes.
        if (InShell(words) is { Words: var inner })
            return inner.Count == 0 || depth == MaxDepth ? [] : (inner.Count == 1 ? Commands(inner[0]) : [inner]).SelectMany(command => Find(command, depth + 1));
        // npx starts a package or one of its commands.
        words = PackageLauncher.NpmCommand(words) ?? words;
        var agent = Agents.FirstOrDefault(agent => words.Count > 0 && agent.Program.IsMatch(words[0]));
        // A prompt in quotes can name an option without setting it.
        string options = string.Join(' ', words.Skip(1).Select(word => word.Any(char.IsWhiteSpace) ? "" : word));
        return agent.Option?.Match(options) is { Success: true } found ? [(agent.Name, found.Value)] : [];
    }

    // The words that a shell runs, or null for another program or without a command. Behind the name of a script, all options belong to that script.
    private static (List<string> Words, bool RunsLine)? InShell(List<string> words)
    {
        var (_, runsLine, pattern) = Shells.FirstOrDefault(shell => shell.Programs.Contains(PackageLauncher.NameOf(words[0]), StringComparer.OrdinalIgnoreCase));
        for (int i = 1; pattern is not null && i < words.Count && pattern.Match(words[i]) is { Success: true } option; i++)
            if (option.Groups["command"].Success)
                return (words.Skip(i + 1).Take(runsLine ? words.Count : 1).ToList(), runsLine);
            else if (option.Groups["value"].Success)
                i++;
        return null;
    }

    private static (string, Regex, Regex) Agent(string name, string program, string? package, string options) => (name,
        Pattern($"""\A(?:(?:.*[\\/])?{Regex.Escape(program)}(?:\.(?:exe|cmd|bat|ps1))?{(package is null ? "" : $"|{Regex.Escape(package)}(?:@.*)?")})\z""", RegexOptions.IgnoreCase),
        Pattern($"""(?<=\A|\s)(?:{options})(?=[\s\0]|\z)"""));

    private static Regex Pattern(string pattern, RegexOptions options = RegexOptions.None) => new(pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
