using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.Sarif;
using Super.Cli.Sbom;

namespace Super.Cli.Dependencies;

/// <summary>Writes one audit as a table, as JSON and as SARIF.</summary>
internal static class AuditWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    internal static void Table(AuditReport report, TextWriter output)
    {
        output.WriteLine($"Dependency audit of {Printable.Clean(report.Target)}");
        if (report.Snapshot is { } created) output.WriteLine($"Advisories from the snapshot of {created.UtcDateTime:yyyy-MM-dd}");
        Rows(output, "Findings", ["SEVERITY", "RULE", "PACKAGE", "DETAILS"], report.Findings.Select(finding => new[]
        {
            Name(finding.Severity), finding.Rule, Package(finding.Package), Details(finding)
        }));
        Rows(output, "Accepted by the policy", ["SEVERITY", "RULE", "PACKAGE", "REASON"], report.Accepted.Select(finding => new[]
        {
            Name(finding.Severity), finding.Rule, Package(finding.Package), Reason(finding.Accepted!)
        }));
        Rows(output, "Packages", ["PACKAGE", "FEED", "LICENSE", "SIGNATURE", "ADVISORIES", "CAPABILITIES"], report.Packages.Select(result => new[]
        {
            Package(result.Package), Printable.Clean(result.Feed ?? "-", 100), License(result.Package.Package), Signature(result), result.Advisories,
            string.Join(", ", Capabilities(result.Package.Package)) is { Length: > 0 } list ? list : "-"
        }));
        Rows(output, "Not checked", ["CHECK", "REASON", "SUBJECTS"], Grouped(report.Gaps).Select(gap => new[]
        {
            gap.Check, gap.Reason, gap.Subjects.Length > 5 ? $"{gap.Subjects.Length}: {string.Join(", ", gap.Subjects.Take(5))}, ..." : string.Join(", ", gap.Subjects)
        }));
        output.WriteLine();
        output.WriteLine($"{report.Packages.Count} packages, {report.Findings.Count} findings, {report.Failing} at or above {Name(report.FailOn)}, {report.Accepted.Count} accepted.");
        int unknown = report.Packages.Count(result => result.Advisories == "not checked");
        if (!report.Complete) output.WriteLine("The audit is incomplete. See Not checked.");
        else if (unknown > 0) output.WriteLine($"{unknown} packages have no advisory data. They are not checked for vulnerabilities, and they are not clean.");
        output.WriteLine("Capabilities are a list for a review and no verdict. " + AuditReport.Weak);
    }

    internal static byte[] ToJson(AuditReport report) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schemaVersion = 1,
        target = report.Target,
        time = report.Time,
        snapshot = report.Snapshot,
        failOn = Name(report.FailOn),
        result = report.ExitCode switch { 0 => "noFindings", 1 => "findings", _ => "incomplete" },
        complete = report.Complete,
        note = AuditReport.Weak,
        packages = report.Packages.Select(result => new
        {
            id = result.Package.Id, version = result.Package.Version, purl = result.Package.Package.Purl, sha256 = result.Package.Package.Sha256,
            origin = result.Package.Origin, path = result.Package.Path, requested = result.Package.Requests.Select(request => request.Range).Distinct(), feed = result.Feed,
            license = result.Package.Package.LicenseExpression, licenseFile = result.Package.Package.LicenseFile,
            signature = Signature(result),
            signers = result.Signature?.Signers.Select(signer => new
            {
                kind = signer.Kind, sha256 = signer.Fingerprint, repository = signer.Repository?.IdnHost, listed = signer.Listed, problem = signer.Problem
            }),
            advisories = result.Advisories,
            assemblies = result.Package.Package.Files.Select(file => new { path = file.Path, sha256 = file.Sha256, capabilities = Names(file.Capabilities) })
        }),
        findings = report.Findings.Select(Entry),
        accepted = report.Accepted.Select(finding => new
        {
            finding = Entry(finding), reason = finding.Accepted!.Reason, until = finding.Accepted.Until
        }),
        notChecked = report.Gaps.Select(gap => new { check = gap.Check, subject = gap.Subject, reason = gap.Reason, blocks = gap.Blocks })
    }, Json);

    private static object Entry(Finding finding) => new
    {
        rule = finding.Rule, aliases = finding.Aliases, severity = Name(finding.Severity), package = finding.Package.Id,
        version = finding.Package.Version, origin = finding.Package.Origin, path = finding.Package.Path, message = finding.Message, link = finding.Link
    };

    // manifest: The text and the address of project.json, or null for a feed
    internal static byte[] ToSarif(AuditReport report, (string Text, string Uri)? manifest)
    {
        var rules = report.Findings.GroupBy(finding => finding.Rule, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var worst = group.MaxBy(finding => finding.Severity)!;
                // Licenses and versions are a matter of policy. GitHub shows a rule with a score as a security alert.
                bool security = !(worst.Rule.EndsWith("-license", StringComparison.Ordinal) || worst.Rule.EndsWith("-version", StringComparison.Ordinal));
                string title = worst.Link == null ? worst.Title : $"{worst.Title} ({worst.Rule})";
                return new SarifRule(worst.Rule, title, title, worst.Help, worst.Link ?? Guide + "#" + worst.Rule, Level(worst.Severity),
                    security ? new Dictionary<string, object> { ["security-severity"] = Score(worst.Severity), ["tags"] = new[] { "security", "dependencies" } }
                        : new Dictionary<string, object> { ["tags"] = new[] { "dependencies" } });
            }).ToArray();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var results = report.Findings.Select(finding =>
        {
            string uri = manifest?.Uri ?? string.Join('/', finding.Package.Origin.Split('/').Select(Uri.EscapeDataString));
            // An alert stays the same alert when the version of the package or the line in the file changes.
            string key = JsonSerializer.Serialize(new[] { finding.Rule, uri, finding.Package.Id.ToLowerInvariant() });
            int occurrence = seen[key] = seen.GetValueOrDefault(key) + 1;
            string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            return new SarifResult(finding.Rule, Level(finding.Severity), $"{Package(finding.Package)}: {Details(finding)}", uri,
                manifest is { } file ? Region(file.Text, finding.Package.Path.FirstOrDefault()) : new(1, 1, 1),
                new Dictionary<string, string>
                {
                    ["superDependency/v1"] = $"{digest}:{occurrence}",
                    // GitHub compares this one. Its own value would come from the line, which many findings share.
                    ["primaryLocationLineHash"] = $"{digest[..16]}:{occurrence}"
                },
                new { package = Printable.Clean(finding.Package.Id), version = finding.Package.Version, severity = Name(finding.Severity) });
        }).ToArray();
        return new SarifLog("Super Dependency Audit", report.IsProject ? "Repository root" : "Root of the package feed", rules, results,
            new { complete = report.Complete, note = AuditReport.Weak })
        {
            InformationUri = new Uri(Guide),
            Notifications = Grouped(report.Gaps.Where(gap => gap.Blocks))
                .Select(gap => new SarifNotification("not-checked/" + gap.Check, $"{gap.Reason} {gap.Subjects.Length}: {string.Join(", ", gap.Subjects.Take(20))}")).ToArray()
        }.Write();
    }

    private const string Guide = "https://github.com/marius-bughiu/super-activities/blob/main/docs/dependency-audit.md";

    /// <summary>The place of a direct dependency in project.json, or the start of the file.</summary>
    internal static SarifRegion Region(string text, string? package)
    {
        int start = text.IndexOf("\"dependencies\"", StringComparison.OrdinalIgnoreCase);
        if (package == null || start < 0) return new(1, 1, 1);
        var match = new Regex("\"" + Regex.Escape(package) + "\"(?=\\s*:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Match(text, start);
        if (!match.Success) return new(1, 1, 1);
        int line = 1 + text.AsSpan(0, match.Index).Count('\n');
        int column = match.Index - text.LastIndexOf('\n', match.Index);
        return new(line, column, column + match.Length);
    }

    internal static string Name(Severity severity) => severity.ToString().ToLowerInvariant();
    private static string Package(AuditPackage package) => Printable.Clean($"{package.Id} {package.Version}", 200);

    private static string Details(Finding finding)
    {
        string text = Printable.Clean(finding.Message).TrimEnd();
        if (text[^1] is not ('.' or '!' or '?' or ')')) text += ".";
        if (finding.Aliases.Count > 0) text += $" Also known as {string.Join(", ", finding.Aliases)}.";
        if (finding.Package.Path.Count > 1) text += $" Comes with {Printable.Clean(string.Join(" > ", finding.Package.Path.SkipLast(1)))}.";
        return text;
    }

    internal static string Reason(AcceptedFinding entry) =>
        Printable.Clean(entry.Reason) + (entry.Until is { } until ? $" (until {until:yyyy-MM-dd})" : "");

    private static string License(InventoryPackage package) =>
        package.Unreadable ? "not checked" : package.LicenseExpression is { } expression ? Printable.Clean(expression, 60) : package.LicenseFile != null ? "file" : "none";

    private static string Signature(PackageResult result) => result.Signature switch
    {
        null => "not checked",
        { State: SignatureState.Unsigned } => "unsigned",
        { State: SignatureState.Invalid } => "invalid",
        { Trusted: true } => "trusted signer",
        // Nothing in trustedSigners names the signer. The certificate itself can still be good.
        { Signers: var signers } => signers.Any(signer => signer.Problem == null) ? "signed" : "signed, not verified"
    };

    private static IEnumerable<string> Capabilities(InventoryPackage package) =>
        Names(package.Files.Aggregate(Sbom.Capabilities.None, (all, file) => all | file.Capabilities));

    private static string[] Names(Capabilities found) => Enum.GetValues<Capabilities>()
        .Where(value => value != Sbom.Capabilities.None && found.HasFlag(value)).Select(value => value switch
        {
            Sbom.Capabilities.PInvoke => "p-invoke", Sbom.Capabilities.ProcessStart => "process-start",
            Sbom.Capabilities.DynamicLoading => "dynamic-loading", Sbom.Capabilities.Native => "native-code", _ => "unreadable"
        }).ToArray();

    private static IEnumerable<(string Check, string Reason, string[] Subjects)> Grouped(IEnumerable<NotChecked> gaps) =>
        gaps.GroupBy(gap => (gap.Check, gap.Reason)).Select(group => (group.Key.Check, Printable.Clean(group.Key.Reason),
            group.Select(gap => Printable.Clean(gap.Subject, 200)).ToArray()));

    internal static string Level(Severity severity) => severity switch { >= Severity.High => "error", Severity.Medium => "warning", _ => "note" };

    // GitHub derives critical, high, medium and low from this number.
    internal static string Score(Severity severity) => severity switch
    {
        Severity.Critical => "9.5", Severity.High => "8.0", Severity.Medium => "5.5", _ => "2.0"
    };

    internal static void Rows(TextWriter output, string title, string[] header, IEnumerable<string[]> rows)
    {
        var all = rows.Prepend(header).ToArray();
        if (all.Length == 1) return;
        var widths = Enumerable.Range(0, header.Length).Select(i => all.Max(row => row[i].Length)).ToArray();
        output.WriteLine();
        output.WriteLine(title);
        foreach (var row in all) output.WriteLine(string.Join("  ", row.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd());
    }
}
