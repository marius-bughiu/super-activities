using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Super.Cli.Sbom;
using Super.Extensions;
using Super.Shared;

namespace Super.Cli.Scan;

/// <summary>Reads one project. It keeps one file in memory at a time and only counts, names and places in the report.</summary>
internal sealed class ProcessScanner
{
    internal const int MaxList = 1000;
    private const long MaxTotal = 256L * 1024 * 1024;
    private static readonly SecretScanner Detectors = new();
    private readonly ProcessReport _report;
    private readonly ProcessFiles _files;
    private readonly HostReader _workflowHosts = new(), _configurationHosts = new();
    private readonly List<SecretFinding> _workflowSecrets = [], _configurationSecrets = [];
    private long _total;
    private bool _sources;

    private ProcessScanner(ProcessReport report, ProcessFiles files) => (_report, _files) = (report, files);

    /// <summary>Fills the report. A file that cannot be read becomes a problem of this process and stops nothing else.</summary>
    internal static async Task RunAsync(ProcessReport report, ProcessFiles files, PackageTargets? targets, bool legacyLayout, CancellationToken token)
    {
        var scanner = new ProcessScanner(report, files);
        try { await scanner.RunAsync(targets, legacyLayout, token); }
        catch (Exception ex) when (ex is not OperationCanceledException && !ExceptionGuard.IsFatal(ex)) { scanner.Problem("", "The project cannot be read completely."); }
        // Whatever stopped the rest, a secret that was found must not get lost.
        scanner.Publish();
        foreach (var problem in files.Problems) report.Problems.Add(problem with { Subject = ScanText.Path(problem.Subject) });
        report.Problems.Sort(static (a, b) => string.CompareOrdinal(a.Subject, b.Subject) is var order and not 0 ? order : string.CompareOrdinal(a.Reason, b.Reason));
    }

    private async Task RunAsync(PackageTargets? targets, bool legacyLayout, CancellationToken token)
    {
        string? manifest = null;
        try
        {
            if (_files.Paths.Contains(ProcessFiles.Manifest)) manifest = await TextAsync(ProcessFiles.Manifest, SourceFile.MaxBytes, token);
            if (manifest != null) ProjectFacts.Read(_report, manifest, targets, legacyLayout);
        }
        // The messages of the JSON reader quote the file.
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            manifest = null;
            Problem(ProcessFiles.Manifest, "The file is no valid JSON object without repeated names.");
        }
        // Such as another encoding, no permission, or an escape sequence for half a character.
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            manifest = null;
            Problem(ProcessFiles.Manifest, "The file cannot be read.");
        }

        // A compiled package has the names of its entry points and none of the files.
        _sources = !_report.IsPackage || legacyLayout || _report.Compatibility.Value == ProjectFacts.Legacy || _files.Paths.Any(IsWorkflow);
        _report.Sources = !_report.IsPackage ? "project" : _sources ? "included" : "none";
        var entries = Entries(manifest, out var tests);
        var states = (entries ?? []).ToDictionary(entry => entry, entry => _files.Paths.Contains(entry) ? IsCode(entry) ? "coded" : "unreadable"
            : !_sources ? IsCode(entry) ? "coded" : "unavailable"
            // Studio leaves test cases out of a package.
            : _report.IsPackage && tests.Contains(entry) ? "unavailable" : _files.MayHide(entry) ? "unreadable" : "missing", StringComparer.Ordinal);
        if (_sources)
        {
            foreach (string path in _files.Paths.Where(IsWorkflow))
                await WorkflowAsync(path, states, token);
            foreach (var (path, state) in states)
                if (state == "missing") Problem(path, "The entry point does not exist.");
                else if (state == "unreadable" && !_files.Paths.Contains(path)) Problem(path, "The entry point cannot be read.");
        }
        if (entries is { Length: > 0 })
        {
            _report.EntryPoints = states.Select(state => new EntryPoint(ScanText.Path(state.Key), state.Value)).ToArray();
            string[] present = states.Values.Where(state => state != "unavailable").ToArray();
            _report.InitializeFirst = !_sources || present.Length == 0 ? Fact.Unavailable<bool>() : present.Contains("notFirst") ? false
                : present.FirstOrDefault(state => state != "first") is { } other ? Fact.Unknown<bool>(other) : true;
        }
        _report.Settings = await ConfigurationAsync(token);
    }

    private void Publish()
    {
        _report.WorkflowHosts = _sources ? new(FactState.Known, Limit(_workflowHosts.Hosts)) : Fact.Unavailable<IReadOnlyList<HostCount>>();
        _report.WorkflowSecrets = _sources ? new(FactState.Known, Limit(_workflowSecrets)) : Fact.Unavailable<IReadOnlyList<SecretFinding>>();
        _report.ConfigurationHosts = new(FactState.Known, Limit(_configurationHosts.Hosts));
        _report.ConfigurationSecrets = new(FactState.Known, Limit(_configurationSecrets));
        if (!_sources) _report.Analysis = Fact.Unavailable<AnalysisResult>();
    }

    /// <summary>The entry points, empty for a library, or null if project.json does not have valid ones.</summary>
    private string[]? Entries(string? manifest, out HashSet<string> tests)
    {
        tests = [];
        if (manifest == null) return null;
        try
        {
            var project = ProjectManifest.Parse(manifest);
            // Windows finds a file under any case.
            var names = _files.Paths.ToLookup(path => path, StringComparer.OrdinalIgnoreCase);
            if (!project.Library)
            {
                tests = [.. project.Tests.Select(Found)];
                return project.Entries.Select(Found).Distinct().ToArray();
            }
            string Found(string entry) => _files.Paths.Contains(entry) ? entry : names[entry].FirstOrDefault() ?? entry;
            _report.EntryPoints = Fact.Absent<IReadOnlyList<EntryPoint>>();
            _report.InitializeFirst = Fact.Absent<bool>();
            return [];
        }
        catch (InvalidDataException ex) { Problem(ProcessFiles.Manifest, ex.Message); } // A text of this tool.
        catch (JsonException) { }
        catch (InvalidOperationException) { Problem(ProcessFiles.Manifest, "The file cannot be read."); }
        return null;
    }

    private static bool IsCode(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsWorkflow(string path) => !InSkippedFolder(path) && (path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || IsCode(path));

    private static bool InSkippedFolder(string path) => path.Split('/').SkipLast(1).Any(ConfigurationFiles.IsSkipped);

    private Task WorkflowAsync(string path, Dictionary<string, string> states, CancellationToken token) => CheckAsync(path, async () =>
    {
        if (await TextAsync(path, SourceFile.MaxBytes, token) is not { } text) return;
        List<LiteralText> literals;
        if (IsCode(path))
        {
            literals = LiteralReader.Code(text);
            if (text.Length > SecretScanner.MaxText) Problem(path, $"The code is longer than {SecretScanner.MaxText} characters. The rest was not read.");
        }
        else
        {
            if (states.ContainsKey(path)) states[path] = XamlWorkflow.Parse(path, text).IsInitialized ? "first" : "notFirst";
            literals = LiteralReader.Xaml(text);
        }
        CheckLength(path, literals.Select(literal => literal.Text));
        foreach (var literal in literals)
        {
            _workflowHosts.Add(literal.Text, literal.Name);
            foreach (string kind in Detectors.Find(literal.Text, literal.Name))
                Add(_workflowSecrets, new("SUPER-SEC-001", ScanText.Path(path), $"line {literal.Line}", literal.Line, kind));
        }
    }, token);

    /// <summary>Reads the configuration files and returns the Super settings.</summary>
    private async Task<Fact<IReadOnlyList<SuperSetting>>> ConfigurationAsync(CancellationToken token)
    {
        var settings = new List<SuperSetting>();
        int found = 0, read = 0;
        foreach (string path in _files.Paths.Where(path => ConfigurationFiles.IsConfiguration(path[(path.LastIndexOf('/') + 1)..]) && !InSkippedFolder(path)))
        {
            bool isSettings = path.StartsWith(SuperSettingsReader.Folder + "/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            if (isSettings) found++;
            await CheckAsync(path, async () =>
            {
                if (await BytesAsync(path, SourceFile.MaxBytes, token) is not { } bytes) return;
                if (ConfigurationFiles.Read(path, new MemoryStream(bytes), Detectors) is not { } values)
                {
                    Problem(path, "The workbook is larger than 2 MiB. It was not read.");
                    return;
                }
                if (bytes.Length > ConfigurationFiles.MaxBytes) Problem(path, "The file is larger than 2 MiB. The rest was not read.");
                CheckLength(path, values.Select(value => value.Value));
                foreach (var value in values)
                {
                    _configurationHosts.Add(value.Value, value.Name);
                    foreach (string kind in Detectors.Find(value.Value, value.Name))
                        Add(_configurationSecrets, new("SUPER-SEC-002", ScanText.Path(path), ScanText.Clean(value.Location), LineOf(value.Location), kind));
                }
                if (!isSettings) return;
                settings.AddRange(SuperSettingsReader.Read(path, SourceFile.Decode(path, bytes).Text));
                read++;
            }, token);
        }
        // A file that cannot be read may change any setting, also one that another file has.
        if (read < found || _files.MayHide(SuperSettingsReader.Folder)) return Fact.Unknown<IReadOnlyList<SuperSetting>>();
        return found == 0 ? Fact.Absent<IReadOnlyList<SuperSetting>>()
            : settings.OrderBy(setting => setting.Configuration, StringComparer.Ordinal).ThenBy(setting => setting.Key, StringComparer.Ordinal).ToArray();
    }

    private void CheckLength(string path, IEnumerable<string> values)
    {
        if (values.Any(value => value.Length > SecretScanner.MaxText))
            Problem(path, $"A value is longer than {SecretScanner.MaxText} characters. The rest of it was not checked for secrets.");
    }

    private static int LineOf(string location) =>
        location.StartsWith("line ", StringComparison.Ordinal) && int.TryParse(location.AsSpan(5), out int line) && line > 0 ? line : 1;

    private async Task CheckAsync(string path, Func<Task> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { await read(); }
        catch (RegexMatchTimeoutException) { Problem(path, "The file took too long. It was not checked completely."); }
        // A message of another reader can quote the file.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or XmlException or JsonException or DecoderFallbackException)
        {
            Problem(path, "The file cannot be read.");
        }
    }

    private async Task<string?> TextAsync(string path, int limit, CancellationToken token) =>
        await BytesAsync(path, limit, token) is { } bytes ? SourceFile.Decode(path, bytes).Text : null;

    private async Task<byte[]?> BytesAsync(string path, int limit, CancellationToken token)
    {
        if (_total > MaxTotal)
        {
            Problem("", "The project has more than 256 MiB of workflows and configuration. The rest was not read.");
            return null;
        }
        var bytes = await _files.ReadAsync(path, limit, token);
        if (bytes == null) Problem(path, $"The file is larger than {limit / (1024 * 1024)} MiB. It was not read.");
        _total += bytes?.Length ?? 0;
        return bytes;
    }

    private static void Add(List<SecretFinding> findings, SecretFinding finding)
    {
        // Counting beyond the limit only has to show that there are more.
        if (findings.Count <= MaxList && !findings.Contains(finding)) findings.Add(finding);
    }

    private IReadOnlyList<T> Limit<T>(IReadOnlyList<T> list)
    {
        if (list.Count <= MaxList) return list;
        Problem("", $"The process has more than {MaxList} hosts or secret findings of one kind. The report has the first {MaxList}.");
        return list.Take(MaxList).ToArray();
    }

    private void Problem(string path, string reason)
    {
        var problem = new Problem(ScanText.Path(path), reason);
        if (!_report.Problems.Contains(problem)) _report.Problems.Add(problem);
    }
}
