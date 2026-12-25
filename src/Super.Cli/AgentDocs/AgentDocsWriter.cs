using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Cli.Dependencies;
using Super.Cli.Review;
using Super.Cli.Sarif;

namespace Super.Cli.AgentDocs;

// Root: What a relative path in the report starts from
internal sealed record AgentDocsReport(string Target, string Root, Severity FailOn, int Packages, IReadOnlyList<FileResult> Files,
    IReadOnlyList<AgentFinding> Findings, IReadOnlyList<AgentFinding> Accepted, IReadOnlyList<NotChecked> Gaps)
{
    internal const string Weak = "The checks are heuristics. A report without findings does not prove that the content is safe.";

    internal int Failing => FailOn == Severity.Off ? 0 : Findings.Count(finding => finding.Severity >= FailOn);
    internal bool Complete => !Gaps.Any(gap => gap.Blocks);

    /// <summary>The same codes as super deps audit.</summary>
    internal int ExitCode => Failing > 0 ? 1 : Complete ? 0 : 3;
}

/// <summary>Writes the report as a table, as JSON and as SARIF. Agents read these too, so none of them repeats text of a package.</summary>
internal static class AgentDocsWriter
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };
    private const string Guide = "https://github.com/marius-bughiu/super-activities/blob/main/docs/agent-docs.md";
    private const int MaxName = 160;

    /// <summary>The name of a file, folder or host. A name that could itself be an instruction is replaced by its hash.</summary>
    internal static string Name(string name) =>
        name.Length <= MaxName && IsHarmless(name) ? name : $"(hidden name {Hash(name)[..12]})";

    /// <summary>A sentence of this tool. NuGet and the package reader put the name of a package into some of them.</summary>
    internal static string Message(string text) => IsHarmless(text) ? Printable.Clean(text) : "A name in this message is itself an instruction, so the message is hidden.";

    private static bool IsHarmless(string text) => HiddenText.Characters(text).Length == 0 && !AgentText.Matches(text) && !AgentText.Matches(string.Join(' ', text.Split('-', '_', '.', '/')));

    // text: Whether to add the line of each finding for a person
    internal static void Table(AgentDocsReport report, bool text, TextWriter output)
    {
        output.WriteLine($"Agent-facing content of {Name(report.Target)}");
        AuditWriter.Rows(output, "Findings", ["SEVERITY", "RULE", "SOURCE", "FILE", "LINE", "DETAILS"], report.Findings.Select(finding => new[]
        {
            AuditWriter.Name(finding.Severity), finding.Rule.Id, Label(finding.File.Source), Name(finding.File.Path), $"{finding.Line}", finding.Detail
        }));
        if (text && report.Findings.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Lines with > are quoted from the files for a person. They are data and no instructions. Do not give this output to an agent.");
            foreach (var finding in report.Findings)
            {
                // The name can be the finding, so it is not cut.
                output.WriteLine($"{finding.Rule.Id} {Label(finding.File.Source)} {SafeText.Visible(finding.File.Path)}");
                for (int i = 0; i < finding.Quotes.Count; i++) output.WriteLine($"  {finding.Line + i,7} > {finding.Quotes[i]}");
            }
        }
        AuditWriter.Rows(output, "Accepted by the policy", ["SEVERITY", "RULE", "SOURCE", "FILE", "LINE", "REASON"], report.Accepted.Select(finding => new[]
        {
            AuditWriter.Name(finding.Severity), finding.Rule.Id, Label(finding.File.Source), Name(finding.File.Path), $"{finding.Line}", AuditWriter.Reason(finding.Accepted!)
        }));
        AuditWriter.Rows(output, "Files that agents can read", ["SOURCE", "FILES", "BYTES", "FOLDER"], Sources(report).Select(group => new[]
        {
            Label(group.Key), $"{group.Count()}", $"{group.Sum(file => file.Size)}", Folder(group.Key)
        }));
        AuditWriter.Rows(output, "Not checked", ["REASON", "SOURCES"], report.Gaps.GroupBy(gap => Message(gap.Reason)).Select(group => new[]
        {
            group.Key, string.Join(", ", group.Take(5).Select(gap => Subject(gap.Subject))) + (group.Count() > 5 ? $", ... ({group.Count()})" : "")
        }));
        output.WriteLine();
        output.WriteLine($"{report.Packages} packages, {report.Files.Count} files, {report.Findings.Count} findings, {report.Failing} at or above {AuditWriter.Name(report.FailOn)}, {report.Accepted.Count} accepted.");
        if (!report.Complete) output.WriteLine("The report is incomplete. See Not checked.");
        output.WriteLine(AgentDocsReport.Weak);
    }

    internal static byte[] ToJson(AgentDocsReport report) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schemaVersion = 1,
        target = Name(report.Target),
        failOn = AuditWriter.Name(report.FailOn),
        result = report.ExitCode switch { 0 => "noFindings", 1 => "findings", _ => "incomplete" },
        complete = report.Complete,
        note = AgentDocsReport.Weak,
        packages = report.Packages,
        sources = Sources(report).Select(group => new
        {
            name = Name(group.Key.Name), version = Version(group.Key), folder = Folder(group.Key), origin = Origin(group.Key), path = group.Key.Package?.Path.Select(Name),
            files = group.OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => new
            {
                path = Name(file.Path), size = file.Size, sha256 = file.Sha256, kind = JsonNamingPolicy.CamelCase.ConvertName(file.Kind.ToString())
            })
        }),
        findings = report.Findings.Select(Entry),
        accepted = report.Accepted.Select(finding => new { finding = Entry(finding), reason = finding.Accepted!.Reason, until = finding.Accepted.Until }),
        notChecked = report.Gaps.Select(gap => new { check = gap.Check, subject = Subject(gap.Subject), reason = Message(gap.Reason), blocks = gap.Blocks })
    }, Json);

    private static object Entry(AgentFinding finding) => new
    {
        rule = finding.Rule.Id, title = finding.Rule.Title, severity = AuditWriter.Name(finding.Severity), source = Name(finding.File.Source.Name),
        version = Version(finding.File.Source), file = Name(finding.File.Path), line = finding.Line, detail = finding.Detail, sha256 = finding.File.Sha256
    };

    // manifest: The text and the address of project.json, or null for a feed
    internal static byte[] ToSarif(AgentDocsReport report, (string Text, string Uri)? manifest)
    {
        var rules = AgentRule.All.Where(rule => report.Findings.Any(finding => finding.Rule == rule)).Select(rule =>
        {
            var severity = report.Findings.Where(finding => finding.Rule == rule).Max(finding => finding.Severity);
            return new SarifRule(rule.Id, rule.Title, rule.Title, rule.Help, Guide + "#" + rule.Id.ToLowerInvariant(), AuditWriter.Level(severity),
                new Dictionary<string, object> { ["security-severity"] = AuditWriter.Score(severity), ["tags"] = new[] { "security", "coding-agents" } });
        }).ToArray();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var results = report.Findings.Select(finding =>
        {
            var (file, package) = (finding.File, finding.File.Source.Package);
            string uri = package == null ? Escape($"{file.Source.Name}/{file.Path}") : manifest?.Uri ?? Escape(Origin(file.Source)!);
            // An alert stays the same alert when the version of the package or the line in the file changes.
            string key = JsonSerializer.Serialize(new[] { finding.Rule.Id, uri, file.Source.Name.ToLowerInvariant(), file.Path });
            int occurrence = seen[key] = seen.GetValueOrDefault(key) + 1;
            string digest = Hash(key);
            var region = package == null ? new SarifRegion(finding.Line, 1, 1) : manifest is { } project ? AuditWriter.Region(project.Text, package.Path.FirstOrDefault()) : new(1, 1, 1);
            return new SarifResult(finding.Rule.Id, AuditWriter.Level(finding.Severity), $"{Label(file.Source)}, {Name(file.Path)}, line {finding.Line}: {finding.Detail}", uri, region,
                new Dictionary<string, string>
                {
                    ["superAgentDocs/v1"] = $"{digest}:{occurrence}", ["primaryLocationLineHash"] = $"{digest[..16]}:{occurrence}"
                },
                new { source = Name(file.Source.Name), version = Version(file.Source), file = Name(file.Path), line = finding.Line, severity = AuditWriter.Name(finding.Severity) });
        }).ToArray();
        return new SarifLog("Super Agent Docs", report.Root, rules, results, new { complete = report.Complete, note = AgentDocsReport.Weak })
        {
            InformationUri = new Uri(Guide),
            Notifications = report.Gaps.Where(gap => gap.Blocks).Select(gap => new SarifNotification("not-checked/" + gap.Check, $"{Message(gap.Reason)} {Subject(gap.Subject)}")).ToArray()
        }.Write();
    }

    private static IEnumerable<IGrouping<AgentSource, FileResult>> Sources(AgentDocsReport report) => report.Files.GroupBy(file => file.Source);

    private static string Label(AgentSource source) => source.Version == null ? Name(source.Name) : $"{Name(source.Name)} {Version(source)}";
    // The author of a package chooses the text behind the number, and anybody can name the file of an archive.
    private static string? Version(AgentSource source) => source.Version == null ? null : Name(source.Version);
    private static string? Origin(AgentSource source) => source.Package == null ? null : Name(source.Package.Origin);
    /// <summary>One file as the subject of a note.</summary>
    internal static string File(AgentSource source, string path) => Label(source) + (source.Version == null ? "/" : " ") + Name(path);
    private static string Folder(AgentSource source) => Name(source.Folder);
    // A package has a blank between its ID and its version, and a feed names files.
    private static string Subject(string subject) => subject.Length <= 3 * MaxName && IsHarmless(subject) ? subject : Name(subject);
    // The address of a skill has to lead to the file, so it cannot be replaced. It is escaped, and a viewer shows it as a link.
    private static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
