namespace Super.Cli.Scan;

internal enum FactState
{
    Known,
    /// <summary>The input has something for it that this version cannot read, or misses something that it should have.</summary>
    Unknown,
    /// <summary>The input does not set it, or it does not apply.</summary>
    Absent,
    /// <summary>This kind of input cannot show it, such as the workflows of a compiled package.</summary>
    Unavailable
}

/// <summary>One value and how the scan knows it. An empty list is a known value.</summary>
// Raw: What the input says instead of a known value, if that is safe to show
internal readonly record struct Fact<T>(FactState State, T? Value = default, string? Raw = null)
{
    internal bool IsKnown => State == FactState.Known;

    public static implicit operator Fact<T>(T value) => new(FactState.Known, value);
}

internal static class Fact
{
    internal static Fact<T> Unknown<T>(string? raw = null) => new(FactState.Unknown, Raw: raw);
    internal static Fact<T> Absent<T>() => new(FactState.Absent);
    internal static Fact<T> Unavailable<T>() => new(FactState.Unavailable);

    /// <summary>The text, or absent without one.</summary>
    internal static Fact<string> Of(string? text) => string.IsNullOrWhiteSpace(text) ? Absent<string>() : ScanText.Clean(text);
}

internal sealed record PackageReference(string Id, string Version);
// State: first, notFirst, coded, missing, unreadable or unavailable
internal sealed record EntryPoint(string File, string State);
// Value: Null if the value could be private
internal sealed record SuperSetting(string Configuration, string Key, string? Value);
internal sealed record HostCount(string Host, int Count);
// Location: The line, the key or the sheet and cell
// Line: The line, or 1 if the location is something else
internal sealed record SecretFinding(string Rule, string File, string Location, int Line, string Kind);
// File: Relative to the project, or empty for the project itself
internal sealed record AnalysisFinding(string Rule, string Name, string Level, string File, int Count);
internal sealed record AnalysisResult(string Tool, Fact<string> Version, Fact<string> Policy, IReadOnlyList<AnalysisFinding> Findings);
// Subject: A file of the process, or an input of the scan
internal sealed record Problem(string Subject, string Reason);

/// <summary>What the scan found out about one project or package.</summary>
// Id: The input and the path in it. Unique in one report and the same in the next scan.
internal sealed record ProcessReport(string Id, bool IsPackage)
{
    /// <summary>project, included for a package with its workflows, or none for a compiled package.</summary>
    internal string Sources { get; set; } = "none";
    internal Fact<string> Name { get; set; } = Fact.Unknown<string>();
    internal Fact<string> Version { get; set; } = Fact.Unknown<string>();
    internal Fact<string> Type { get; set; } = Fact.Unknown<string>();
    internal Fact<string> Compatibility { get; set; } = Fact.Unknown<string>();
    internal Fact<string> DotNet { get; set; } = Fact.Unknown<string>();
    internal Fact<string> MinimumRobot { get; set; } = Fact.Unknown<string>();
    internal Fact<string> Studio { get; set; } = Fact.Unknown<string>();
    internal Fact<string> Language { get; set; } = Fact.Unknown<string>();
    internal Fact<IReadOnlyList<PackageReference>> Dependencies { get; set; } = Fact.Unknown<IReadOnlyList<PackageReference>>();
    internal Fact<IReadOnlyList<EntryPoint>> EntryPoints { get; set; } = Fact.Unknown<IReadOnlyList<EntryPoint>>();
    internal Fact<bool> InitializeFirst { get; set; } = Fact.Unknown<bool>();
    internal Fact<IReadOnlyList<SuperSetting>> Settings { get; set; } = Fact.Unknown<IReadOnlyList<SuperSetting>>();
    internal Fact<IReadOnlyList<HostCount>> WorkflowHosts { get; set; } = Fact.Unknown<IReadOnlyList<HostCount>>();
    internal Fact<IReadOnlyList<HostCount>> ConfigurationHosts { get; set; } = Fact.Unknown<IReadOnlyList<HostCount>>();
    internal Fact<IReadOnlyList<SecretFinding>> WorkflowSecrets { get; set; } = Fact.Unknown<IReadOnlyList<SecretFinding>>();
    internal Fact<IReadOnlyList<SecretFinding>> ConfigurationSecrets { get; set; } = Fact.Unknown<IReadOnlyList<SecretFinding>>();
    internal Fact<AnalysisResult> Analysis { get; set; } = Fact.Absent<AnalysisResult>();
    internal List<Problem> Problems { get; } = [];

    internal Fact<IReadOnlyList<PackageReference>> SuperPackages => Dependencies.IsKnown
        ? Dependencies.Value!.Where(package => package.Id.StartsWith("M.Super.", StringComparison.OrdinalIgnoreCase)).ToArray() : new Fact<IReadOnlyList<PackageReference>>(Dependencies.State);
    internal IEnumerable<SecretFinding> Secrets => [.. WorkflowSecrets.Value ?? [], .. ConfigurationSecrets.Value ?? []];
    internal bool HasFindings => Secrets.Any() || Analysis.Value?.Findings.Any(finding => finding.Level == "error") == true;
}

// OtherProjects: Files called project.json that do not come from UiPath Studio
// OtherPackages: Packages without a project, such as libraries and activities
internal sealed record ScanReport(IReadOnlyList<ProcessReport> Processes, int OtherProjects, int OtherPackages, IReadOnlyList<Problem> Problems)
{
    internal bool Complete => Problems.Count == 0 && Processes.All(process => process.Problems.Count == 0);
    /// <summary>A finding counts more than a gap, as in super deps audit.</summary>
    internal int ExitCode => Processes.Any(process => process.HasFindings) ? 1 : Complete ? 0 : 3;
}
