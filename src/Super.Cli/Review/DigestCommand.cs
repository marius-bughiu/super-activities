using System.Text.Json;
using Super.Cli.Xaml;
using Super.Extensions;
using Super.Shared;
using static Super.Shared.ManifestEntries;

namespace Super.Cli.Review;

internal sealed record DigestCommand(string Target, int MaxSize, string? Output)
{
    internal const int DefaultSize = 32_000;

    internal const string Usage = """
        super digest <file.xaml|folder|project.json> [--max-size <bytes>] [--output <new file>]

        Print a compact outline of one workflow or of a project with all its workflows, for example for a coding agent.
        The limit is 32000 bytes unless --max-size says otherwise. The last line names what was left out.
        Values that look like a secret are hidden.
        Exit codes: 0 success, 2 invalid input or failure, 3 a file could not be read.
        """;

    internal static DigestCommand Parse(string[] args)
    {
        var (operands, values) = DiffCommand.Arguments(args, "--max-size", "--output");
        return operands is [var target]
            ? new(target, DiffCommand.Size(values) ?? DefaultSize, values.TryGetValue("--output", out string? output) ? Path.GetFullPath(output) : null)
            : throw new ArgumentException();
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["digest", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        DigestCommand command;
        try { command = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var digest = await command.ReadAsync(token);
            await DiffCommand.SaveAsync(digest.Write(command.MaxSize), command.Output, output, token);
            return digest.Files.Any(file => file.Tree == null) ? 3 : 0;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            error.WriteLine(DiffCommand.Message(ex));
            return 2;
        }
    }

    private async Task<Digest> ReadAsync(CancellationToken token)
    {
        string target = Path.GetFileName(Target).Equals("project.json", StringComparison.OrdinalIgnoreCase) && File.Exists(Target)
            ? Path.GetDirectoryName(Path.GetFullPath(Target))! : Target;
        using var source = ReviewSource.Local(target, token) ?? throw new InvalidDataException("The file or folder does not exist.");
        List<string> project = [];
        var entries = new List<string>();
        if (!source.IsFile)
        {
            if (!source.Files.ContainsKey("project.json")) throw new InvalidDataException("Expected a XAML file or a folder with a project.json.");
            byte[]? manifest;
            try { manifest = await source.ReadAsync("project.json", token); }
            catch (InvalidDataException) { throw new InvalidDataException("project.json cannot be opened. Check its permissions and whether another program locks it."); }
            if (manifest == null) throw new InvalidDataException("project.json is larger than 32 MiB.");
            using var document = JsonDocument.Parse(SourceFile.Decode("project.json", manifest).Text, ManifestEntries.Options);
            project = Describe(document.RootElement);
            entries.Add(Relative(Text(document.RootElement, "main")));
            entries.AddRange(Workflows(document.RootElement).Select(path => Relative(path)));
        }
        var files = new List<DigestFile>();
        // The outline starts where the process starts.
        foreach (string path in source.Files.Keys.Where(path => ReviewSource.Kind(path) == FileKind.Workflow)
            .OrderBy(path => entries.IndexOf(path) is >= 0 and var index ? index : int.MaxValue).ThenBy(path => path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                byte[] content = await source.ReadAsync(path, token) ?? throw new InvalidDataException("The file is larger than 32 MiB.");
                files.Add(new(path, WorkflowTree.Parse(SourceFile.Decode(path, content).Text), null));
            }
            catch (Exception ex) when (Comparison.Problem(ex) is { } reason) { files.Add(new(path, null, reason)); }
        }
        return new(project, files);
    }

    private static List<string> Describe(JsonElement root)
    {
        var design = Property(root, "designOptions");
        string[] facts = [Text(design, "outputType") ?? "Process", Text(root, "targetFramework") ?? "Windows - Legacy", Text(root, "expressionLanguage") ?? "VisualBasic"];
        var lines = new List<string> { $"Project {Digest.Quote(Text(root, "name") ?? "")} ({string.Join(", ", facts.Select(Digest.Plain))}), main {Digest.Plain(Text(root, "main") ?? "not set")}" };
        if (Text(root, "description") is { Length: > 0 } description) lines.Add("Description: " + Digest.Plain(description));
        if (Property(root, "dependencies") is { ValueKind: JsonValueKind.Object } packages && packages.EnumerateObject().ToArray() is { Length: > 0 } list)
            lines.Add("Dependencies: " + string.Join(", ", list.Select(package => Digest.Plain($"{package.Name} {package.Value}"))));
        return lines;
    }
}
