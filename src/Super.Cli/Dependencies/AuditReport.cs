using NuGet.Versioning;

namespace Super.Cli.Dependencies;

/// <summary>A problem in one package. Rule is an advisory ID or the name of a check.</summary>
internal sealed record Finding(string Rule, string Title, Severity Severity, AuditPackage Package, string Message, string Help)
{
    internal string? Link { get; init; }
    internal IReadOnlyList<string> Aliases { get; init; } = [];
    internal AcceptedFinding? Accepted { get; init; }
}

internal sealed record PackageResult(AuditPackage Package, string? Feed, string Advisories, PackageSignature? Signature);

internal sealed record AuditReport(string Target, bool IsProject, DateTimeOffset Time, DateTimeOffset? Snapshot, Severity FailOn,
    IReadOnlyList<PackageResult> Packages, IReadOnlyList<Finding> Findings, IReadOnlyList<Finding> Accepted, IReadOnlyList<NotChecked> Gaps)
{
    internal const string Weak = "Few advisories cover UiPath packages. No finding is weak evidence that a package is safe.";

    internal int Failing => FailOn == Severity.Off ? 0 : Findings.Count(finding => finding.Severity >= FailOn);
    internal bool Complete => !Gaps.Any(gap => gap.Blocks);

    /// <summary>0 clean, 1 findings, 3 incomplete. A finding is certain, so it wins.</summary>
    internal int ExitCode => Failing > 0 ? 1 : Complete ? 0 : 3;
}
