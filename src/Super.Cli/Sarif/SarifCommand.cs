using System.Text;
using Super.Extensions;

namespace Super.Cli.Sarif;

internal sealed record SarifCommand(string Project, string Input, string? Repository,
    string? Output, string Policy, bool Studio)
{
    internal const string Usage = """
        super sarif <folder|project.json> --input <analysis.json>
            [--repository <root>] [--output <new file>] [--policy <effective label>] [--studio]

        Convert a complete uip rpa analyze JSON report to SARIF 2.1.0.
        --studio reads the Studio.CommandLine.exe dictionary instead.
        Paths default to the project root. Output defaults to stdout.
        """;

    internal static SarifCommand Parse(string[] args)
    {
        if (args.Length < 2 || args[0] != "sarif" || !Value(args[1])) throw new ArgumentException();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            string key = args[i];
            string value = key switch
            {
                "--studio" => "true",
                "--input" or "--repository" or "--output" or "--policy"
                    when ++i < args.Length && Value(args[i]) => args[i],
                _ => throw new ArgumentException()
            };
            if (!values.TryAdd(key, value)) throw new ArgumentException();
        }
        var policy = values.GetValueOrDefault("--policy", "unknown");
        if (policy.Length > 128 || policy.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._:-".Contains(c)))
            throw new ArgumentException();
        return new(Path.GetFullPath(args[1]), PathOption("--input") ?? throw new ArgumentException(),
            PathOption("--repository"), PathOption("--output"), policy, values.ContainsKey("--studio"));

        static bool Value(string value) => !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');
        string? PathOption(string key) => values.TryGetValue(key, out string? value) ? Path.GetFullPath(value) : null;
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["sarif", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }

        SarifCommand command;
        try { command = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            var report = AnalyzerReport.Parse(SourceFile.Read(command.Input).Text, command.Studio);
            var map = new SourceMap(command.Project, command.Repository);
            var json = SarifWriter.Write(report, map, command.Policy);
            token.ThrowIfCancellationRequested();
            if (command.Output == null)
                output.Write(Encoding.UTF8.GetString(json));
            else
                await ReportFile.SaveAsync(command.Output, json, token);
            return 0;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Parser and path diagnostics may include private analysis details.
            error.WriteLine(ex switch
            {
                OperationCanceledException => "SARIF conversion cancelled.",
                InvalidDataException => "Expected complete uip rpa analyze 1.208.0 JSON and matching sources. Use --studio for Studio.CommandLine.exe.",
                _ => "SARIF conversion failed. Check source paths, report encoding and permissions. Use a new output file."
            });
            return 2;
        }
    }
}
