using System.ComponentModel;
using System.Globalization;
using System.Text;
using Super.Extensions;

namespace Super.Cli.Review;

internal sealed record DiffCommand(string Base, string Head, string Format, int? MaxSize, string? Repository, bool Commits, string? Output)
{
    // GitHub refuses a comment with more than 65,536 characters. The rest is for the marker of the action.
    internal const int DefaultMarkdownSize = 60_000;
    // The first lines alone can take this much if the names are long.
    internal const int MinSize = 4_000;

    internal const string Usage = """
        super diff <base> <head> [--format text|markdown|json] [--max-size <bytes>]
            [--commits] [--repository <folder>] [--output <new file>]

        Compare UiPath workflows, project.json and the Object Repository without layout changes.
        A version is a file, a folder or a Git branch, tag or commit. main:Orders is the folder Orders
        in main. A commit next to a folder means the same folder in that commit, unless --repository
        names the repository to read. With --commits both versions are always read from Git, also
        if a file or folder has the same name.
        Values that look like a secret are hidden. --max-size limits text and Markdown (default 60000 for Markdown).
        Exit codes: 0 no changes, 1 changes, 2 invalid input or failure, 3 no changes, but a file
        could not be compared.
        """;

    internal static DiffCommand Parse(string[] args)
    {
        bool commits = args.Count(arg => arg == "--commits") switch { 0 => false, 1 => true, _ => throw new ArgumentException() };
        var (operands, values) = Arguments([.. args.Where(arg => arg != "--commits")], "--format", "--max-size", "--repository", "--output");
        if (operands is not [var before, var after]) throw new ArgumentException();
        string format = values.GetValueOrDefault("--format", "text");
        if (format is not ("text" or "markdown" or "json") || format == "json" && values.ContainsKey("--max-size")) throw new ArgumentException();
        return new(before, after, format, Size(values) ?? (format == "markdown" ? DefaultMarkdownSize : null),
            values.TryGetValue("--repository", out string? root) ? Path.GetFullPath(root) : null, commits,
            values.TryGetValue("--output", out string? output) ? Path.GetFullPath(output) : null);
    }

    /// <summary>Splits the arguments behind the command. No value can start with a hyphen, so none can become an option of git.</summary>
    internal static (List<string> Operands, Dictionary<string, string> Values) Arguments(string[] args, params string[] options)
    {
        var operands = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            bool option = options.Contains(args[i]);
            string value = !option ? args[i] : i + 1 < args.Length ? args[i + 1] : throw new ArgumentException();
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-') || option && !values.TryAdd(args[i++], value)) throw new ArgumentException();
            if (!option) operands.Add(value);
        }
        return (operands, values);
    }

    internal static int? Size(Dictionary<string, string> values) => !values.TryGetValue("--max-size", out string? text) ? null
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int size) && size >= MinSize ? size : throw new ArgumentException();

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["diff", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        DiffCommand command;
        try { command = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var (before, after) = await ReviewSource.OpenAsync(command.Base, command.Head, command.Repository, command.Commits, token);
            DiffReport report;
            using (before)
            using (after) report = await new Comparison(before, after).RunAsync(token);
            await SaveAsync(command.Format == "json" ? DiffJson.Write(report) : new DiffText(command.Format == "markdown").Write(report, command.MaxSize),
                command.Output, output, token);
            return report.ExitCode;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            error.WriteLine(Message(ex));
            return 2;
        }
    }

    internal static async Task SaveAsync(string text, string? file, TextWriter output, CancellationToken token)
    {
        // The same line ends on every system. The limit of a report counts its bytes, and Windows would add one to each line.
        if (file == null) await output.WriteAsync(text.AsMemory(), token);
        else await ReportFile.SaveAsync(file, Encoding.UTF8.GetBytes(text), token);
    }

    // Other messages can contain a path or text from a file.
    internal static string Message(Exception ex) => ex switch
    {
        OperationCanceledException => "Cancelled.",
        GitRepository.IncompleteCloneException => ex.Message,
        Win32Exception => "Git is required to compare commits. Put it in a folder of the PATH environment variable.",
        _ => Comparison.Problem(ex) ?? "Cannot read the input or write the report. Check the paths and permissions. Use a new output file."
    };
}
