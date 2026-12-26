using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Super.Cli.Review;
using Super.Cli.Sarif;

namespace Super.Cli.Scan;

/// <summary>Writes the report without a time or a full path, so two scans of the same input are equal.</summary>
internal static class ScanWriter
{
    private const string Guide = "https://github.com/marius-bughiu/super-activities/blob/main/docs/";
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // docs/scan.schema.json describes this.
    internal static byte[] ToJson(ScanReport report) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schemaVersion = 1,
        complete = report.Complete,
        processes = report.Processes.Select(process => new
        {
            id = process.Id,
            kind = process.IsPackage ? "package" : "project",
            sources = process.Sources,
            complete = process.Problems.Count == 0,
            name = Node(process.Name),
            version = Node(process.Version),
            type = Node(process.Type),
            compatibility = Node(process.Compatibility),
            dotNet = Node(process.DotNet),
            minimumRobotVersion = Node(process.MinimumRobot),
            studioVersion = Node(process.Studio),
            expressionLanguage = Node(process.Language),
            dependencies = Node(process.Dependencies),
            entryPoints = Node(process.EntryPoints, entries => entries.Select(entry => new { file = entry.File, superInitialize = entry.State })),
            superInitializeFirst = Node(process.InitializeFirst),
            superPackages = Node(process.SuperPackages),
            superSettings = Node(process.Settings, settings => settings.Select(setting => new
            {
                configuration = setting.Configuration, key = setting.Key, value = setting.Value, hidden = setting.Value == null
            })),
            hosts = new { workflows = Node(process.WorkflowHosts), configuration = Node(process.ConfigurationHosts) },
            secrets = new { workflows = Node(process.WorkflowSecrets, Secrets), configuration = Node(process.ConfigurationSecrets, Secrets) },
            analysis = Node(process.Analysis, analysis => new
            {
                tool = analysis.Tool, version = Node(analysis.Version), policy = Node(analysis.Policy),
                errors = Count(analysis, "error"), warnings = Count(analysis, "warning"), notes = Count(analysis, "note"), findings = analysis.Findings
            }),
            problems = process.Problems
        }),
        otherProjects = report.OtherProjects,
        otherPackages = report.OtherPackages,
        problems = report.Problems
    }, Json);

    private static object Secrets(IReadOnlyList<SecretFinding> findings) =>
        findings.Select(finding => new { rule = finding.Rule, file = finding.File, location = finding.Location, kind = finding.Kind });

    private static int Count(AnalysisResult analysis, string level) => analysis.Findings.Where(finding => finding.Level == level).Sum(finding => finding.Count);

    private static object Node<T>(Fact<T> fact, Func<T, object>? value = null) => new
    {
        state = Name(fact.State), value = !fact.IsKnown ? null : value == null ? (object?)fact.Value : value(fact.Value!), raw = fact.Raw
    };

    private static string Name(FactState state) => state.ToString().ToLowerInvariant();

    /// <summary>One row for each process. New columns go to the end.</summary>
    internal static byte[] ToCsv(ScanReport report)
    {
        var columns = new (string Name, Func<ProcessReport, string> Value)[]
        {
            ("id", process => process.Id),
            ("kind", process => process.IsPackage ? "package" : "project"),
            ("sources", process => process.Sources),
            ("complete", process => process.Problems.Count == 0 ? "true" : "false"),
            ("name", process => Cell(process.Name)),
            ("version", process => Cell(process.Version)),
            ("type", process => Cell(process.Type)),
            ("compatibility", process => Cell(process.Compatibility)),
            ("dotNet", process => Cell(process.DotNet)),
            ("minimumRobotVersion", process => Cell(process.MinimumRobot)),
            ("studioVersion", process => Cell(process.Studio)),
            ("expressionLanguage", process => Cell(process.Language)),
            ("dependencies", process => List(process.Dependencies, package => $"{package.Id} {package.Version}")),
            ("entryPoints", process => List(process.EntryPoints, entry => $"{entry.File} ({entry.State})")),
            ("superInitializeFirst", process => Cell(process.InitializeFirst, first => first ? "true" : "false")),
            ("superPackages", process => List(process.SuperPackages, package => $"{package.Id} {package.Version}")),
            ("superSettings", process => List(process.Settings, setting => $"{setting.Configuration}/{setting.Key}={setting.Value ?? "(hidden)"}")),
            ("workflowHosts", process => List(process.WorkflowHosts, host => $"{host.Host} ({host.Count})")),
            ("configurationHosts", process => List(process.ConfigurationHosts, host => $"{host.Host} ({host.Count})")),
            ("workflowSecrets", process => Cell(process.WorkflowSecrets, Number)),
            ("configurationSecrets", process => Cell(process.ConfigurationSecrets, Number)),
            ("analyzerErrors", process => Cell(process.Analysis, analysis => Count(analysis, "error").ToString(CultureInfo.InvariantCulture))),
            ("analyzerWarnings", process => Cell(process.Analysis, analysis => Count(analysis, "warning").ToString(CultureInfo.InvariantCulture))),
            ("problems", process => string.Join("; ", process.Problems.Select(Text)))
        };
        var text = new StringBuilder();
        text.AppendJoin(',', columns.Select(column => column.Name)).Append("\r\n");
        foreach (var process in report.Processes) text.AppendJoin(',', columns.Select(column => Quote(column.Value(process)))).Append("\r\n");
        // Excel reads UTF-8 only with this mark.
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static string Number<T>(IReadOnlyList<T> list) => list.Count.ToString(CultureInfo.InvariantCulture);

    private static string List<T>(Fact<IReadOnlyList<T>> fact, Func<T, string> item) => Cell(fact, list => string.Join("; ", list.Select(item)));

    private static string Cell<T>(Fact<T> fact, Func<T, string>? text = null) => fact switch
    {
        { IsKnown: true } => text?.Invoke(fact.Value!) ?? fact.Value!.ToString()!,
        { Raw: { } raw } => $"({Name(fact.State)}: {raw})",
        _ => $"({Name(fact.State)})"
    };

    // A cell that starts with one of these signs is a formula for a spreadsheet, also in quotes. Excel also reads the wide
    // forms. A leading apostrophe makes it text. Excel cuts a cell after 32,767 characters.
    internal static string Quote(string cell)
    {
        const int limit = 32_000;
        if (cell.TrimStart() is [var first, ..] && "=+-@\uFF1D\uFF0B\uFF0D\uFF20".Contains(first)) cell = "'" + cell;
        if (cell.Length > limit) cell = cell[..(char.IsHighSurrogate(cell[limit - 1]) ? limit - 1 : limit)] + "...";
        return "\"" + cell.Replace("\"", "\"\"") + "\"";
    }

    internal static byte[] ToSarif(ScanReport report)
    {
        SarifRule[] secrets =
        [
            Secret("SUPER-SEC-001", "Hardcoded secret in a workflow", "A workflow or code file has text with the form or the name of a credential."),
            Secret("SUPER-SEC-002", "Hardcoded secret in a project file", "project.json or a configuration file has text with the form or the name of a credential.")
        ];
        var analyzed = report.Processes.Where(process => process.Analysis.IsKnown)
            .SelectMany(process => process.Analysis.Value!.Findings, (process, finding) => (Process: process, Finding: finding)).ToArray();
        var rules = analyzed.GroupBy(entry => entry.Finding.Rule, StringComparer.Ordinal).Where(group => secrets.All(rule => rule.Id != group.Key))
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new SarifRule(group.Key, group.First().Finding.Name, group.First().Finding.Name,
                "Open the workflow in Studio and run Analyze File.", null, group.First().Finding.Level)).Concat(secrets);
        var results = report.Processes.SelectMany(process => process.Secrets, (process, finding) => Result(process, finding.Rule, "error", finding.File,
                $"Hardcoded {finding.Kind} in {process.Id}/{finding.File}, {finding.Location}.", finding.Location + "/" + finding.Kind, finding.Line))
            .Concat(analyzed.Select(entry => Result(entry.Process, entry.Finding.Rule, entry.Finding.Level, entry.Finding.File,
                $"{entry.Finding.Name} in {entry.Process.Id}/{entry.Finding.File}. Findings: {entry.Finding.Count}.", entry.Finding.Name + "/" + entry.Finding.Level, 1)));
        return new SarifLog("Super Scan", "Folder that contains the inputs of the scan", rules.ToArray(), results.ToArray(), new { complete = report.Complete })
        {
            InformationUri = new Uri(Guide + "scan.md"),
            Notifications = Problems(report).Select(problem => new SarifNotification("not-scanned", Text(problem))).ToArray()
        }.Write();
    }

    private static SarifRule Secret(string id, string title, string description) => new(id, title, description,
        "Move the value to a credential asset in Orchestrator. Then change it, because every copy of the project still has it.",
        Guide + "security-rules.md#" + id.ToLowerInvariant(), "error",
        new Dictionary<string, object> { ["security-severity"] = "8.0", ["tags"] = new[] { "security" } });

    // key: Tells findings in one file apart, without the line of the file
    private static SarifResult Result(ProcessReport process, string rule, string level, string file, string message, string key, int line)
    {
        string path = file.Length == 0 ? process.Id : $"{process.Id}/{file}";
        return new(rule, level, message, string.Join('/', path.Split('/').Select(Uri.EscapeDataString)), new(line, 1, 1),
            new Dictionary<string, string> { ["superScan/v1"] = $"{rule}/{path}/{key}" }, new { process = process.Id });
    }

    /// <summary>The problems of the inputs and of all processes.</summary>
    internal static IEnumerable<Problem> Problems(ScanReport report) => report.Problems.Concat(report.Processes.SelectMany(process =>
        process.Problems.Select(problem => problem with { Subject = problem.Subject.Length == 0 ? process.Id : $"{process.Id}/{problem.Subject}" })));

    private static string Text(Problem problem) => problem.Subject.Length == 0 ? problem.Reason : $"{problem.Subject}: {problem.Reason}";

    internal static void Summary(ScanReport report, TextWriter output)
    {
        const int shown = 20;
        var processes = report.Processes;
        // The log of a pipeline can take a name for one of its commands.
        void Write(string line) => output.WriteLine(SafeText.Log(line));
        Write($"Processes: {processes.Count}. {string.Join(", ", processes.GroupBy(process => Cell(process.Compatibility), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Count()} {group.Key}"))}".TrimEnd());
        Write($"Super Initialize is not first: {processes.Count(process => process.InitializeFirst is { IsKnown: true, Value: false })}");
        if (report.OtherPackages > 0) Write($"Other packages without a project: {report.OtherPackages}");
        if (report.OtherProjects > 0) Write($"Other files called project.json, not from UiPath Studio: {report.OtherProjects}");
        Section("Secrets", processes.SelectMany(process => process.Secrets, (process, finding) => $"{finding.Rule} {process.Id}/{finding.File} {finding.Location}: {finding.Kind}"));
        Section("Analyzer errors", processes.SelectMany(process => process.Analysis.Value?.Findings.Where(finding => finding.Level == "error") ?? [],
            (process, finding) => $"{finding.Rule} {process.Id}/{finding.File}: {finding.Count}"));
        Section("Not scanned", Problems(report).Select(Text));

        void Section(string title, IEnumerable<string> lines)
        {
            var all = lines.ToArray();
            if (all.Length == 0) return;
            Write($"{title}: {all.Length}");
            foreach (string line in all.Take(shown)) Write("  " + line);
            if (all.Length > shown) Write($"  and {all.Length - shown} more. Use --json for all of them.");
        }
    }
}
