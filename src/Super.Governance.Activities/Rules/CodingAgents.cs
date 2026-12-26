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

    // A script starts a few agents. More of them would only cost time.
    private const int MaxAgents = 50;

    // A prompt can name an option without setting it.
    private static readonly Regex Prompt = Pattern("""
        "[^"\n]*[ \t][^"\n]*"|'[^'\n]*[ \t][^'\n]*'
        """.Trim());

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var activity in scan.Activities)
        {
            if (!string.IsNullOrWhiteSpace(activity.AnnotationText))
                continue;
            string type = AnalyzerModels.TypeName(activity);
            var inputs = DynamicCommands.Inputs.Where(input => input.Type == type).Select(input => WorkflowScan.Member(activity, input.Names)).OfType<ActivityMember>().ToArray();
            // A program and its arguments make one command line.
            var lines = new List<string> { "" };
            foreach (var input in inputs)
            {
                var texts = scan.TraceBefore(activity, input.Model).SelectMany(value => value.Literals)
                    .Where(literal => literal.IsValue).Select(literal => literal.Text).Distinct().Take(10).ToArray();
                if (texts.Length > 0)
                    lines = lines.SelectMany(line => texts.Select(text => $"{line} {text}")).ToList();
            }
            var member = inputs.Length > 0 ? inputs[^1] : default;
            if (scan.ReadCode(activity) is { } code)
            {
                lines = ProcessCode.CommandLines(code).ToList();
                member = WorkflowScan.Member(activity, "Code") ?? default;
            }
            foreach (var (name, option) in lines.SelectMany(Find).DistinctBy(found => found.Name))
                yield return new($"starts {name} with {option}, so it acts without asking. No annotation gives the reason.", activity, member.Model);
        }
    }

    // Reads the agents from left to right. The prompt of the first one can name another agent with its options.
    private static IEnumerable<(string Name, string Option)> Find(string line)
    {
        for (int count = 0; count < MaxAgents; count++)
        {
            var (agent, start) = Agents.Select(agent => (Agent: agent, Start: agent.Program.Match(line))).Where(found => found.Start.Success)
                .OrderBy(found => found.Start.Index).FirstOrDefault();
            if (start is null)
                yield break;
            // A quoted path ends behind the program.
            line = line[(start.Index + start.Length)..];
            line = Prompt.Replace(line[0] is '"' or '\'' ? line[1..] : line, " ");
            // Another command can follow in the same script.
            if (agent.Option.Match(line.Split('\n', '|', ';', '&')[0]) is { Success: true } found)
                yield return (agent.Name, found.Groups["option"].Value);
        }
    }

    private static (string, Regex, Regex) Agent(string name, string program, string? package, string options) => (name,
        Pattern($"""(?<![\w.@-])(?:{Regex.Escape(program)}(?:\.exe|\.cmd|\.ps1)?{(package is null ? "" : $"|{Regex.Escape(package)}(?:@[\\w.-]+)?")})(?=["'\s])""", RegexOptions.IgnoreCase),
        Pattern($"""(?<=[\s"'])(?<option>{options})(?=[\s"'\0]|\z)"""));

    private static Regex Pattern(string pattern, RegexOptions options = RegexOptions.None) => new(pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
