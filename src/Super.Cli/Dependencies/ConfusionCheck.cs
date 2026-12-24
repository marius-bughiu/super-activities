using NuGet.Configuration;
using NuGet.Packaging;
using Super.Extensions;

namespace Super.Cli.Dependencies;

// A restore takes an ID from whichever feed answers. If the ID of a private package exists on a public feed,
// or anyone can register it there, a stranger can supply the next version.
internal sealed class ConfusionCheck(ConfusionPolicy policy, NuGetConfiguration configuration, Func<string, NuGetFeed> open, string workspace,
    List<Finding> findings, List<NotChecked> gaps)
{
    private sealed record Candidate(AuditPackage Package, PackageSignature Signature)
    {
        /// <summary>A copy of a package from a public feed, for example from a mirror. It is not private.</summary>
        internal bool Public { get; set; }
        /// <summary>Why nobody can say whether it is a copy, or null.</summary>
        internal string? Unknown { get; set; }
        /// <summary>The signatures that say this feed made them. Anyone with a certificate can write that.</summary>
        internal IEnumerable<PackageSigner> From(string feed) => Signature.Signers.Where(signer =>
            signer is { Kind: "repository", Repository: { } origin } && NuGetConfiguration.SameFeed(origin.AbsoluteUri, feed));
    }

    private readonly List<(Candidate Candidate, PackageSource Source, bool Exists)> _answers = [];
    private readonly List<(Candidate Candidate, PackageSource Source, string Error)> _failures = [];
    private bool _nugetAnswered;

    internal async Task RunAsync(IReadOnlyList<AuditPackage> packages, Func<AuditPackage, Task<PackageSignature>> read, CancellationToken token)
    {
        var candidates = new List<Candidate>();
        foreach (var package in packages)
        {
            if (package.Feed == null) gaps.Add(new("confusion", $"{package.Id} {package.Version}", "Nothing records which feed the package came from."));
            else if (!NuGetConfiguration.MatchesFeed(policy.PublicFeeds, package.Feed)) candidates.Add(new(package, await read(package)));
        }

        // publicFeeds can also name a folder with copies of public packages. There is nothing to ask in it.
        foreach (var source in configuration.Sources.Where(source => !source.IsLocal && NuGetConfiguration.MatchesFeed(policy.PublicFeeds, source.Source)))
        {
            try { await AskAsync(source, candidates, token); }
            catch (UnavailableException error) { gaps.Add(new("confusion", source.Name, error.Message)); }
        }

        foreach (var answer in _answers.Where(answer => !answer.Candidate.Public).GroupBy(answer => answer.Candidate))
        {
            var candidate = answer.Key;
            string? unknown = candidate.Unknown;
            if (!_nugetAnswered && candidate.From(Audit.NuGetOrg).Any() && answer.Any(entry => entry.Exists))
                unknown ??= "The signature names nuget.org, which gave no answer that could confirm it.";
            if (unknown != null) gaps.Add(new("confusion", $"{candidate.Package.Id} {candidate.Package.Version}", unknown));
            else foreach (var (_, source, exists) in answer) Report(candidate.Package, source, exists);
        }
        foreach (var (candidate, source, error) in _failures.Where(failure => !failure.Candidate.Public))
            gaps.Add(new("confusion", $"{candidate.Package.Id} {candidate.Package.Version}", $"{source.Name} did not say whether it has this ID. {error}"));
    }

    private async Task AskAsync(PackageSource source, List<Candidate> candidates, CancellationToken token)
    {
        var feed = open(source.Source);
        var signed = candidates.Where(candidate => candidate.From(source.Source).Any()).ToArray();
        if (signed.Length > 0)
        {
            // A mirror keeps the signature of the public feed, and only that feed can say which certificates it uses.
            // This also works where this computer does not trust an old one. The certificate alone proves nothing,
            // because a private feed on the same server can use it too.
            try
            {
                var certificates = await feed.SigningCertificatesAsync(token);
                _nugetAnswered |= NuGetConfiguration.SameFeed(source.Source, Audit.NuGetOrg);
                foreach (var candidate in signed)
                    candidate.Public |= candidate.From(source.Source).Any(signer => certificates.Contains(signer.Fingerprint));
            }
            catch (UnavailableException error)
            {
                foreach (var candidate in signed) candidate.Unknown = $"The signature names {source.Name}, which did not confirm it. {error.Message}";
            }
        }
        foreach (var chunk in candidates.Where(candidate => !candidate.Public)
                     .GroupBy(candidate => candidate.Package.Id, StringComparer.OrdinalIgnoreCase).Chunk(8))
        {
            var answers = await Task.WhenAll(chunk.Select(async group =>
            {
                try { return (Known: await feed.VersionsAsync(group.Key, token), Error: ""); }
                catch (UnavailableException error) { return (Known: null, Error: error.Message); }
            }));
            // Without a single answer the feed is down, and the next packages would wait for the same error.
            if (answers.All(static answer => answer.Known == null)) throw new UnavailableException(answers[0].Error);
            foreach (var (group, (known, error)) in chunk.Zip(answers))
                foreach (var candidate in group)
                {
                    if (known == null)
                    {
                        _failures.Add((candidate, source, error));
                        continue;
                    }
                    _answers.Add((candidate, source, known.Count > 0));
                    if (!known.Contains(candidate.Package.Version)) continue;
                    try { candidate.Public = await IsCopyAsync(feed, candidate.Package, token); }
                    catch (UnavailableException unavailable)
                    {
                        candidate.Unknown = $"The package cannot be compared with the one on {source.Name}. {unavailable.Message}";
                    }
                }
        }
    }

    // The hash that NuGet calls the content hash leaves the signature out. A feed may add its own.
    private async Task<bool> IsCopyAsync(NuGetFeed feed, AuditPackage package, CancellationToken token)
    {
        string file = Path.Combine(workspace, $"compare-{Guid.NewGuid():N}.nupkg");
        try
        {
            await feed.DownloadAsync(package.Id, package.Version, file, token);
            return Hash(file) == Hash(package.Package.ArchiveFile!);
        }
        catch (Exception error) when (error is not (OperationCanceledException or UnavailableException) && !ExceptionGuard.IsFatal(error))
        {
            // The parsers throw many types for damaged input.
            throw new UnavailableException("One of the archives cannot be read.");
        }
        finally { File.Delete(file); }

        string Hash(string archive)
        {
            using var reader = new PackageArchiveReader(archive);
            return reader.GetContentHash(token);
        }
    }

    private void Report(AuditPackage package, PackageSource feed, bool exists)
    {
        string from = configuration.Describe(package.Feed!);
        var allowed = configuration.Mapping.IsEnabled ? configuration.Mapping.GetConfiguredPackageSources(package.Id) : [];
        string mapping = configuration.Mapping.IsEnabled && !allowed.Contains(feed.Name, StringComparer.OrdinalIgnoreCase)
            ? " Package source mapping keeps this ID away from the public feed in NuGet. It is not verified that Studio and the Robot follow it." : "";
        const string help = "Use an ID prefix that you have reserved on nuget.org, map the ID to the private feed, and pin exact versions.";
        if (exists)
            findings.Add(new("dependency-confusion", "Private package ID on a public feed", policy.Exists, package,
                $"The package came from {from}, but {feed.Name} also has this ID, with different content.{mapping}", help));
        // Only nuget.org lets anyone publish. A reserved prefix belongs to one owner.
        else if (NuGetConfiguration.SameFeed(feed.Source, Audit.NuGetOrg) && !Policy.MatchesAny(policy.ReservedIds, package.Id))
            findings.Add(new("available-public-id", "Private package ID that is free on nuget.org", policy.Available, package,
                $"The package came from {from}. Nobody uses this ID on nuget.org, so a stranger could register it.{mapping}", help));
    }
}
