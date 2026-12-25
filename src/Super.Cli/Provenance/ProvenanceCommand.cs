using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Cli.Review;
using Super.Extensions;

namespace Super.Cli.Provenance;

internal sealed record ProvenanceCommand(string? Base, string Head, string Repository, bool AsJson, bool Squashed, string? Output)
{
    // The log of a pipeline needs no more. The JSON report has every file.
    private const int MaxListed = 200;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

    internal const string Usage = """
        super provenance check [<base>] <head> [--repository <folder>] [--squashed]
            [--format text|json] [--output <new file>]

        Check that every file that a coding agent wrote or changed between two Git commits has a
        recorded review of exactly the content in <head>. Reviews are in .super/provenance.json.
        Without <base> the whole history of <head> is checked.
        A review counts if a commit without a coding agent added it. --squashed also accepts it from
        a squash merge that names an agent. Use this only behind a check of each pull request.
        This needs the complete history. Trailers and reviews are declared, not proven.
        Exit codes: 0 every such file has a review, 1 a review is missing, 2 invalid input or failure.
        """;

    internal static ProvenanceCommand Parse(string[] args)
    {
        if (args is not ["provenance", "check", ..]) throw new ArgumentException();
        bool squashed = args.Count(arg => arg == "--squashed") switch { 0 => false, 1 => true, _ => throw new ArgumentException() };
        var (operands, values) = DiffCommand.Arguments([.. args[1..].Where(arg => arg != "--squashed")], "--repository", "--format", "--output");
        if (operands.Count is not (1 or 2)) throw new ArgumentException();
        string format = values.GetValueOrDefault("--format", "text");
        if (format is not ("text" or "json")) throw new ArgumentException();
        return new(operands.Count == 2 ? operands[0] : null, operands[^1], Path.GetFullPath(values.GetValueOrDefault("--repository", ".")), format == "json", squashed,
            values.TryGetValue("--output", out string? output) ? Path.GetFullPath(output) : null);
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["provenance", "--help" or "-h"] or ["provenance", "check", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        ProvenanceCommand command;
        try { command = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var report = await new ProvenanceCheck(command.Repository, command.Squashed).RunAsync(command.Base, command.Head, token);
            await DiffCommand.SaveAsync(command.AsJson ? Json(report) : Text(report), command.Output, output, token);
            return report.Passed ? 0 : 1;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            error.WriteLine(DiffCommand.Message(ex));
            return 2;
        }
    }

    private static string Safe(string text) => SafeText.Log(SafeText.Whole(text));

    private static string Text(ProvenanceReport report)
    {
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append('\n');
        static string Count(int count, string one, string many) => count == 1 ? "1 " + one : $"{count} {many}";
        var open = report.Files.Where(file => file.State != ReviewState.Reviewed).ToList();
        Line($"Checked {Count(report.Commits, "commit", "commits")}. {report.AgentCommits} of them {(report.AgentCommits == 1 ? "names" : "name")} a coding agent.");
        if (report.BaseIgnored) Line($"{ProvenanceFile.Path} of the first version is invalid. Its entries were ignored.");
        if (report.Files.Length == 0) Line("No file in the result comes from a coding agent.");
        else Line($"{report.Files.Length - open.Count} of {Count(report.Files.Length, "file", "files")} from a coding agent {(report.Files.Length - open.Count == 1 ? "has" : "have")} a review.");
        foreach (var file in open.Take(MaxListed))
        {
            Line();
            Line($"{Safe(file.Path)}: {Reason(file.State)}");
            Line($"  agent {Safe(file.Agent)}" + (file.Commit == null ? $", from {ProvenanceFile.Path}" : $", commit {file.Commit[..12]}"));
            Line($"  sha256 {file.Sha256}");
        }
        if (open.Count > MaxListed) Line($"\nAnd {open.Count - MaxListed} more. Use --format json to see all of them.");
        if (report.Deleted.Length != 0)
        {
            Line();
            Line("Removed by a coding agent, so there is nothing to compare. Review this in the pull request:");
            foreach (string path in report.Deleted.Take(MaxListed)) Line("  " + Safe(path));
            if (report.Deleted.Length > MaxListed) Line($"  And {report.Deleted.Length - MaxListed} more.");
        }
        if (open.Count == 0) return text.ToString();
        Line();
        Line($"A person reviews each file, adds an entry like this to the files in {ProvenanceFile.Path}, fills in the");
        Line("reviewer and commits it without a coding agent. The name stays in the history. An ID works too.");
        foreach (var file in open.Take(MaxListed))
            Line($"  {{ \"path\": {Quote(file.Path)}, {(file.Kind == EntryKind.File ? "" : $"\"kind\": \"{Kind(file)}\", ")}\"sha256\": \"{file.Sha256}\", \"agent\": {Quote(file.Agent)}, \"reviewer\": \"\" }}");
        return text.ToString();

        static string Quote(string value) => Escape(JsonSerializer.Serialize(SafeText.Whole(value)));
    }

    private static string Kind(AgentFile file) => JsonNamingPolicy.CamelCase.ConvertName(file.Kind.ToString());

    private static string Reason(ReviewState state) => state switch
    {
        ReviewState.Missing => "No review is recorded.",
        ReviewState.OtherContent => "The review is for another version. The file changed after it.",
        ReviewState.AgentReviewer => "The reviewer is a coding agent or a placeholder.",
        _ => "A commit of a coding agent added the review. A person has to commit it."
    };

    private static string Json(ProvenanceReport report)
    {
        static JsonNode? Value(string text) => SafeText.Whole(text);
        var root = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["base"] = report.Base,
            ["head"] = report.Head,
            ["passed"] = report.Passed,
            ["commits"] = report.Commits,
            ["agentCommits"] = report.AgentCommits,
            ["files"] = new JsonArray([.. report.Files.Select(file => new JsonObject
            {
                ["path"] = Value(file.Path),
                ["kind"] = Kind(file),
                ["sha256"] = file.Sha256,
                ["review"] = JsonNamingPolicy.CamelCase.ConvertName(file.State.ToString()),
                ["agent"] = Value(file.Agent),
                ["commit"] = file.Commit
            })]),
            ["deleted"] = new JsonArray([.. report.Deleted.Select(Value)]),
            ["baseIgnored"] = report.BaseIgnored
        };
        return Escape(root.ToJsonString(Indented)) + "\n";
    }

    // Only a string can hold these characters, and there the escape means the same.
    private static string Escape(string json) => json.Replace("##", @"#\u0023");
}
