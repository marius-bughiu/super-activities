using NuGet.Common;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Super.Cli.Dependencies;

/// <summary>Applies a policy to a set of packages.</summary>
// web: Null for an offline audit. Nothing else here can reach the network.
internal sealed class Audit(Policy policy, NuGetConfiguration configuration, WebReader? web, Snapshot? snapshot, DateTimeOffset now)
{
    internal const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    private readonly List<Finding> _findings = [];
    private readonly List<NotChecked> _gaps = [];
    private readonly Dictionary<AuditPackage, PackageSignature> _signatures = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AuditPackage, string> _advisories = new(ReferenceEqualityComparer.Instance);

    internal async Task<AuditReport> RunAsync(string target, bool isProject, PackageSet set, CancellationToken token)
    {
        _gaps.AddRange(set.Gaps);
        var packages = set.Packages.OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase).ThenBy(package => package.Number).ToArray();
        var readable = packages.Where(package => !package.Package.Unreadable).ToArray();
        await CheckAdvisoriesAsync(packages, token);
        await CheckSignaturesAsync(readable, token);
        CheckVersions(packages);
        CheckLicenses(readable);
        CheckFeeds(packages);
        CheckIds(packages);
        if (policy.Confusion.Enabled) await CheckConfusionAsync(readable.Where(package => !package.IsSubject).ToArray(), set.Workspace, token);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var findings = _findings.Where(finding => finding.Severity != Severity.Off)
            .Select(finding => finding with { Accepted = Accept(finding, today) })
            .OrderByDescending(finding => finding.Severity).ThenBy(finding => finding.Package.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(finding => finding.Package.Number).ThenBy(finding => finding.Rule, StringComparer.Ordinal).ToArray();
        return new(target, isProject, now, snapshot?.Created, policy.FailOn,
            packages.Select(package => new PackageResult(package, package.Feed == null ? null : configuration.Describe(package.Feed),
                _advisories.GetValueOrDefault(package, "not checked"), _signatures.GetValueOrDefault(package))).ToArray(),
            findings.Where(finding => finding.Accepted == null).ToArray(), findings.Where(finding => finding.Accepted != null).ToArray(),
            _gaps.Distinct().OrderBy(gap => gap.Check, StringComparer.Ordinal).ThenBy(gap => gap.Subject, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private AcceptedFinding? Accept(Finding finding, DateOnly today) =>
        finding.Aliases.Prepend(finding.Rule).Select(rule => policy.Accepts(rule, finding.Package.Id, today)).FirstOrDefault(entry => entry != null);

    private void Add(string rule, string title, Severity severity, AuditPackage package, string message, string help) =>
        _findings.Add(new(rule, title, severity, package, message, help));

    private async Task CheckAdvisoriesAsync(AuditPackage[] all, CancellationToken token)
    {
        // Nobody publishes advisories for the process that you are about to release.
        var packages = all.Where(package => !(package.IsTarget && package.IsProcess)).ToArray();
        foreach (var package in all.Except(packages)) _advisories[package] = "not applicable";
        var sources = snapshot?.Sources ?? Online().ToArray();
        if (snapshot != null && now - snapshot.Created > TimeSpan.FromDays(policy.Advisories.MaxSnapshotAgeDays))
            _gaps.Add(new("advisories", "snapshot", $"The snapshot is older than {policy.Advisories.MaxSnapshotAgeDays} days."));
        if (packages.Length == 0) return;
        if (sources.Count == 0)
        {
            _gaps.Add(new("advisories", "all packages", "The policy names no source of advisories."));
            return;
        }

        var answers = new List<IReadOnlyList<PackageAdvisories>>();
        foreach (var source in sources)
        {
            try { answers.Add(await source.FindAsync(packages, token)); }
            catch (UnavailableException error) { _gaps.Add(new("advisories", source.Name, error.Message)); }
        }
        if (answers.Count == 0) return;
        for (int i = 0; i < packages.Length; i++)
        {
            var package = packages[i];
            var found = Merge(answers.SelectMany(answer => answer[i].Found));
            foreach (var advisory in found)
                _findings.Add(new(advisory.Id, "Package with a known vulnerability", advisory.Severity ?? policy.Advisories.UnknownSeverity, package,
                    (advisory.Summary ?? "This version has a known vulnerability.") + (advisory.Unread ? " (Its details could not be read.)" : advisory.Severity == null ? " (No severity given.)" : ""),
                    "Update to a version that the advisory names as fixed. For a dependency of a dependency, update the package that brings it in.")
                {
                    Aliases = advisory.Aliases, Link = AdvisoryId.Link(advisory.Id)
                });
            foreach (var advisory in found.Where(advisory => advisory.Unread))
                _gaps.Add(new("advisories", $"{advisory.Id} for {package.Id} {package.Version}", "The severity and the details of this advisory could not be read."));
            bool data = answers.Any(answer => answer[i].HasData), withheld = answers.Any(answer => answer[i].Withheld);
            _advisories[package] = found.Count > 0 ? "found" : data ? "none for this version" : "not checked";
            if (!data || withheld)
                _gaps.Add(new("advisories", $"{package.Id} {package.Version}", !withheld ? "No source has any advisory for this ID."
                        : package.IsProcess ? "The archive has a project.json, so OSV was not asked about it." : "OSV was not asked, because the policy keeps this ID private.",
                    Blocks: policy.Advisories.WithoutData == MissingData.Incomplete));
        }
    }

    private IEnumerable<IAdvisorySource> Online()
    {
        if (web == null) yield break;
        if (policy.Advisories.Osv) yield return new OsvApi(web, policy.Advisories.PrivateIds);
        foreach (string address in policy.Advisories.Nuget)
        {
            NuGetFeed? feed = null;
            yield return new NuGetAdvisories(configuration.Describe(address),
                token => NuGetAdvisories.DownloadAsync(web, feed ??= Feed(address), token));
        }
    }

    private NuGetFeed Feed(string address) => new(web!, address, configuration.Credential(address));

    // Both sources use the ID of GitHub for most advisories. The higher severity wins.
    private static IReadOnlyList<Advisory> Merge(IEnumerable<Advisory> found)
    {
        var merged = new List<Advisory>();
        foreach (var advisory in found)
        {
            int same = merged.FindIndex(other => other.Id == advisory.Id || other.Aliases.Contains(advisory.Id) || advisory.Aliases.Contains(other.Id));
            if (same < 0) merged.Add(advisory);
            else
                merged[same] = merged[same] with
                {
                    Severity = merged[same].Severity > advisory.Severity || advisory.Severity == null ? merged[same].Severity : advisory.Severity,
                    Summary = merged[same].Summary ?? advisory.Summary,
                    Unread = merged[same].Unread || advisory.Unread,
                    Aliases = merged[same].Aliases.Concat(advisory.Aliases).Append(advisory.Id).Except([merged[same].Id]).Distinct().ToArray()
                };
        }
        return merged;
    }

    private async Task CheckSignaturesAsync(AuditPackage[] packages, CancellationToken token)
    {
        if (policy.Signatures.Mode == SignatureMode.Off) return;
        bool required = policy.Signatures.Mode == SignatureMode.Require
            || policy.Signatures.Mode == SignatureMode.Configuration && configuration.SignatureMode == SignatureValidationMode.Require;
        var check = new SignatureCheck(configuration.TrustedSigners);
        foreach (var package in packages)
        {
            var signature = _signatures[package] = await check.CheckAsync(package.Package.ArchiveFile!, token);
            if (signature.State == SignatureState.Invalid)
                Add("invalid-signature", "Package with an invalid signature", policy.Signatures.Invalid, package,
                    "The content does not match the signature, or the signature is damaged.",
                    "Do not install this file. Download the package again from its original feed and compare the hashes.");
            else if (!required || signature.Trusted) continue;
            else if (signature.State == SignatureState.Unsigned)
                Add("unsigned-package", "Package without a signature", policy.Signatures.Untrusted, package,
                    "The package is not signed, but signatures are required.",
                    "Take the package from a feed that signs it, or sign it with a certificate from trustedSigners.");
            else
                Add("untrusted-signer", "Package from an unknown signer", policy.Signatures.Untrusted, package,
                    signature.Signers.FirstOrDefault(signer => signer.Listed) is { } listed ? $"The {listed.Kind} signature is from a trusted signer, but {listed.Problem}."
                        : "No signer of the package is in trustedSigners. SHA-256 of the certificate: "
                            + string.Join(", ", signature.Signers.Select(signer => $"{signer.Fingerprint} ({signer.Kind}{(signer.Repository is { } feed ? " " + feed.IdnHost : "")})")) + ".",
                    "Verify the certificate with its owner. Then add it to trustedSigners in the NuGet configuration of the Robot.");
        }
    }

    private void CheckVersions(AuditPackage[] packages)
    {
        foreach (var package in packages)
        {
            if (package.Number.IsPrerelease)
                Add("prerelease-version", "Prerelease version", policy.Versions.Prerelease, package, "This is a prerelease version.",
                    "Use a stable version in production.");
            // Each project needs its own correction, so each one gets a finding.
            foreach (var (origin, requested) in package.Requests.Distinct())
                if (VersionRange.TryParse(requested, allowFloating: true, out var range) && range.IsFloating)
                    Add("floating-version", "Floating version", policy.Versions.Floating, package with { Origin = origin, Path = [package.Id] },
                        $"The project asks for {requested}, so each restore can pick another version.",
                        "Pin one version, for example [1.2.3].");
        }
    }

    private void CheckLicenses(AuditPackage[] packages)
    {
        foreach (var package in packages)
        {
            if (package.Package.LicenseExpression is { } expression)
            {
                if (!LicenseCheck.Permits(policy.Licenses, expression))
                    Add("denied-license", "License outside the policy", policy.Licenses.Denied, package, $"The policy does not permit {expression}.",
                        "Replace the package, or record the review of its license in the accepted list of the policy.");
            }
            // Studio writes no license into a process.
            else if (!package.IsProcess)
                Add("unknown-license", "License without an SPDX expression", policy.Licenses.Missing, package,
                    package.Package.LicenseFile == null ? "The package declares no license expression or file."
                        : $"The license is the file {package.Package.LicenseFile} in the package.",
                    "Read the terms of the package. Then record the review in the accepted list of the policy.");
        }
    }

    private void CheckFeeds(AuditPackage[] packages)
    {
        if (policy.Feeds.Approved.Length == 0 || policy.Feeds.Unapproved == Severity.Off) return;
        foreach (var package in packages.Where(package => !package.IsSubject))
        {
            if (package.Feed == null) _gaps.Add(new("feeds", $"{package.Id} {package.Version}", "Nothing records which feed the package came from."));
            else if (!NuGetConfiguration.MatchesFeed(policy.Feeds.Approved, package.Feed))
                Add("unapproved-feed", "Package from an unapproved feed", policy.Feeds.Unapproved, package,
                    $"The package came from {configuration.Describe(package.Feed)}, which is not an approved feed.",
                    "Remove the feed from the NuGet configuration, or add its address to feeds.approved.");
        }
    }

    private void CheckIds(AuditPackage[] packages)
    {
        if (policy.Typosquats.Similar == Severity.Off) return;
        var check = new IdCheck(policy.Typosquats.KnownIds);
        foreach (var package in packages)
            if (check.Imitates(package.Id) is { } known)
                Add("similar-id", "Package ID that resembles a known one", policy.Typosquats.Similar, package,
                    $"The ID is easy to confuse with {known}.",
                    "Check the publisher. If the package is right, add its ID to typosquats.knownIds.");
    }

    private async Task CheckConfusionAsync(AuditPackage[] packages, string workspace, CancellationToken token)
    {
        if (packages.Length == 0) return;
        if (web == null)
        {
            _gaps.Add(new("confusion", "all dependencies", "An offline audit cannot ask the public feeds."));
            return;
        }
        // The policy can turn the report about signatures off. The signature still tells where a package was published.
        var check = new SignatureCheck([]);
        await new ConfusionCheck(policy.Confusion, configuration, Feed, workspace, _findings, _gaps).RunAsync(packages,
            async package => _signatures.GetValueOrDefault(package) ?? await check.CheckAsync(package.Package.ArchiveFile!, token), token);
    }
}
