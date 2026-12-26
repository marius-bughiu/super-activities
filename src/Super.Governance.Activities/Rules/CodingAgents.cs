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

    // The option in front of the command that a shell runs.
    private static readonly (string[] Programs, Regex Option)[] Shells =
    [
        (["cmd"], Pattern(@"\A/[ck]\z", RegexOptions.IgnoreCase)),
        (["powershell", "pwsh"], Pattern(@"\A[-/]c(?:ommand)?\z", RegexOptions.IgnoreCase)),
        (["bash", "sh", "zsh"], Pattern(@"\A-[a-z]*c\z")),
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
        var lines = program is null ? Texts(text) : Texts(program).SelectMany(name => Texts(text).Select(arguments => $"\"{name.Trim('"')}\" {arguments}"));
        foreach (string line in lines)
        {
            var commands = Commands(line).ToList();
            // A shell runs what follows a sign such as &. Any other program gets all words as its arguments.
            if (!script && commands.Count > 0 && AfterShell(commands[0]) == 0)
                commands = [commands.SelectMany(words => words).ToList()];
            foreach (var found in commands.SelectMany(words => Find(words, 0)))
                yield return found;
        }
    }

    private static string[] Texts(IEnumerable<Expression> values) => values.SelectMany(value => value.Literals)
        .Where(literal => literal.IsValue).Select(literal => literal.Text).Distinct().Take(10).ToArray();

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
        if (AfterShell(words) is > 0 and var start)
        {
            // A single word is a script in quotes.
            words = words.Skip(start).ToList();
            return words.Count == 0 || depth == MaxDepth ? [] : (words.Count == 1 ? Commands(words[0]) : [words]).SelectMany(command => Find(command, depth + 1));
        }
        // The first word behind the options of npx names the package.
        if (PackageLauncher.AfterNpm(PackageLauncher.NameOf(words[0]).ToLowerInvariant(), words.Skip(1).ToList()) is { } position)
            words = words.Skip(1 + position).SkipWhile(word => word.StartsWith('-')).ToList();
        var agent = Agents.FirstOrDefault(agent => words.Count > 0 && agent.Program.IsMatch(words[0]));
        // A prompt in quotes can name an option without setting it.
        string options = string.Join(' ', words.Skip(1).Select(word => word.Any(char.IsWhiteSpace) ? "" : word));
        return agent.Option?.Match(options) is { Success: true } found ? [(agent.Name, found.Value)] : [];
    }

    // The position behind the option that makes a shell run a command, or 0.
    private static int AfterShell(List<string> words) => Shells.FirstOrDefault(shell =>
        shell.Programs.Contains(PackageLauncher.NameOf(words[0]), StringComparer.OrdinalIgnoreCase)).Option is { } option ? words.FindIndex(1, option.IsMatch) + 1 : 0;

    private static (string, Regex, Regex) Agent(string name, string program, string? package, string options) => (name,
        Pattern($"""\A(?:(?:.*[\\/])?{Regex.Escape(program)}(?:\.(?:exe|cmd|bat|ps1))?{(package is null ? "" : $"|{Regex.Escape(package)}(?:@.*)?")})\z""", RegexOptions.IgnoreCase),
        Pattern($"""(?<=\A|\s)(?:{options})(?=[\s\0]|\z)"""));

    private static Regex Pattern(string pattern, RegexOptions options = RegexOptions.None) => new(pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
