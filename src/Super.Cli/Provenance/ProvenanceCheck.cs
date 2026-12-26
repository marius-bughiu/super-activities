using System.Security.Cryptography;
using System.Text;

namespace Super.Cli.Provenance;

/// <summary>Why a file has no valid review. Reviewed means that it has one.</summary>
internal enum ReviewState { Reviewed, Missing, OtherContent, AgentReviewer, AgentCommit }

/// <summary>A file that an agent wrote or changed. Commit is set if a commit names the agent, and not only an entry.</summary>
internal sealed record AgentFile(string Path, EntryKind Kind, string Sha256, ReviewState State, string Agent, string? Commit);

internal sealed record ProvenanceReport(string? Base, string Head, int Commits, int AgentCommits, AgentFile[] Files, string[] Deleted, bool BaseIgnored)
{
    internal bool Passed => Files.All(file => file.State == ReviewState.Reviewed);
}

/// <summary>One file of a commit. Exact is false if its name is not valid UTF-8.</summary>
internal readonly record struct GitFile(EntryKind Kind, string Id, bool Exact);

/// <summary>
/// Answers one question: does every file that an agent wrote or changed in a range of commits have a recorded review of
/// exactly the content that the last commit has? The rules are in docs/provenance.md.
/// </summary>
internal sealed class ProvenanceCheck(string folder, bool squashed)
{
    private const int MaxCommits = 50_000, MaxVersions = 5_000;
    private readonly Dictionary<string, HashSet<ProvenanceEntry>?> _versions = new(StringComparer.Ordinal);
    private readonly Dictionary<(EntryKind, string), string> _hashes = [];

    // before: null checks the whole history.
    internal async Task<ProvenanceReport> RunAsync(string? before, string after, CancellationToken token)
    {
        // Without all commits the range would look shorter than it is, and the check would pass by accident.
        if (!await GitRepository.IsCompleteAsync(folder, token))
            throw new InvalidDataException("This is a shallow clone, so commits are missing. Fetch the complete history, for example with fetch-depth: 0.");
        string head = await GitRepository.CommitAsync(folder, after, token);
        string? target = before == null ? null : await GitRepository.CommitAsync(folder, before, token);
        string[] bases = target == null ? [] : await GitRepository.MergeBasesAsync(folder, target, [head], token);
        if (target != null && bases.Length == 0) throw new InvalidDataException("The two versions have no common commit.");
        var commits = await GitRepository.CommitsAsync(folder, head, target, MaxCommits, token);
        // An empty range is a wrong order of the versions, or the same version twice.
        if (commits.Count == 0) throw new InvalidDataException("The second version has no commit that the first one does not have. Nothing was checked.");
        var named = commits.Select(commit => (commit.Id, Agents: KnownAgents.In(commit).ToArray())).Where(commit => commit.Agents.Length != 0).ToList();
        var agents = named.ToDictionary(commit => commit.Id, commit => commit.Agents[0]);
        var changes = await GitRepository.ChangesAsync(folder, commits, token);
        var parents = commits.ToDictionary(commit => commit.Id, commit => Math.Max(1, commit.Parents.Length));

        using var objects = new GitRepository.Objects(folder);
        var files = await FilesAsync(head, token);
        var old = new List<Dictionary<string, GitFile>>();
        foreach (string common in bases) old.Add(await FilesAsync(common, token));

        var (entries, known, accepted, ignored) = await EntriesAsync(objects, files, old, changes, agents, parents, token);
        var names = new LaterNames(commits, changes);
        var origins = new Dictionary<string, (string Agent, string? Commit)>(StringComparer.Ordinal);
        names.Follow(origins, Own(changes, parents).Where(own => agents.ContainsKey(own.Key.Commit)).Select(own => (own.Key.Path, own.Key.Commit))
            .Concat(await DiscardedAsync(commits.Where(commit => agents.ContainsKey(commit.Id)), token))
            .Select(own => new AgentMark(own.Path, agents[own.Commit], own.Commit, own.Commit)), token);
        // An entry makes a file an agent's file for good. Also one that this range removed.
        names.Follow(origins, await MarksAsync(objects, entries.Union(accepted), known, names, changes, token), token);

        // A file shows one agent. No other one that a commit of the range or an entry names is a reviewer either.
        var declared = named.SelectMany(commit => commit.Agents).Concat(entries.Select(entry => entry.Agent)).SelectMany(KnownAgents.Parts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byPath = entries.ToLookup(entry => entry.Path, StringComparer.Ordinal);
        var found = new List<AgentFile>();
        var deleted = new List<string>();
        foreach (var (path, (agent, commit)) in origins.OrderBy(origin => origin.Key, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (path == ProvenanceFile.Path) continue;
            if (!files.TryGetValue(path, out var file))
            {
                if (commit != null && !names.Has(path) && old.Any(version => version.ContainsKey(path))) deleted.Add(path);
                continue;
            }
            // Two such names can look the same here, so one could hide the other.
            if (!file.Exact) throw new InvalidDataException("A coding agent changed a file whose name is not valid UTF-8. No entry can name it. Rename the file.");
            // The target already has this content. An agent's change that was taken back needs no review.
            if (old.Any(version => version.TryGetValue(path, out var same) && same == file)) continue;
            string hash = await HashAsync(objects, file.Kind, file.Id, token);
            found.Add(new(path, file.Kind, hash, State(byPath[path], accepted, file.Kind, hash, agent, declared), agent, commit));
        }
        return new(target, head, commits.Count, agents.Count, [.. found], [.. deleted], ignored);
    }

    private static ReviewState State(IEnumerable<ProvenanceEntry> entries, HashSet<ProvenanceEntry> accepted, EntryKind kind, string hash, string agent, HashSet<string> declared)
    {
        // Somebody can also name an agent that the table does not know, as the agent and as the reviewer.
        var names = entries.Select(entry => entry.Model ?? "").Append(agent).SelectMany(KnownAgents.Parts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool ByAgent(ProvenanceEntry entry) => KnownAgents.Parts(entry.Reviewer!).Any(part => names.Contains(part) || declared.Contains(part)) || KnownAgents.IsNoPerson(entry.Reviewer);
        var reviews = entries.Where(entry => entry.Reviewer != null).ToList();
        var exact = reviews.Where(entry => entry.Kind == kind && entry.Sha256 == hash).ToList();
        return exact.Any(entry => !ByAgent(entry) && accepted.Contains(entry)) ? ReviewState.Reviewed
            : exact.Any(entry => !ByAgent(entry)) ? ReviewState.AgentCommit
            : exact.Count != 0 ? ReviewState.AgentReviewer
            : reviews.Count != 0 ? ReviewState.OtherContent : ReviewState.Missing;
    }

    private async Task<Dictionary<string, GitFile>> FilesAsync(string commit, CancellationToken token)
    {
        var files = new Dictionary<string, GitFile>(StringComparer.Ordinal);
        // Several names can look the same here, but only one of them is valid. An invalid one must not hide behind it.
        foreach (var (path, exact, kind, id) in await GitRepository.EntriesAsync(folder, commit, token))
            if (!exact || !files.ContainsKey(path)) files[path] = new(kind, id, exact);
        return files;
    }

    /// <summary>
    /// The files where a merge left out what one side had changed, because it kept another side. The result equals a parent
    /// then, so a comparison with each parent alone shows no change of its own.
    /// </summary>
    private async Task<List<(string Path, string Commit)>> DiscardedAsync(IEnumerable<GitCommit> commits, CancellationToken token)
    {
        var found = new List<(string, string)>();
        // One start of Git compares many commits, but its answer has a limit.
        foreach (var merges in commits.Where(commit => commit.Parents.Length > 1).Chunk(100))
        {
            var pairs = new List<(string, string)>();
            var sides = new List<(string Side, string Merge, int Bases)>();
            foreach (var merge in merges)
            {
                string[] both = merge.Parents.Length == 2 ? await GitRepository.MergeBasesAsync(folder, merge.Parents[0], [merge.Parents[1]], token) : [];
                foreach (string side in merge.Parents)
                {
                    string[] bases = merge.Parents.Length == 2 ? both : await GitRepository.MergeBasesAsync(folder, side, merge.Parents.Where(parent => parent != side), token);
                    sides.Add((side, merge.Id, bases.Length));
                    pairs.Add((side, merge.Id));
                    pairs.AddRange(bases.Select(common => (side, common)));
                }
            }
            var differences = await GitRepository.DifferencesAsync(folder, pairs, token);
            int next = 0;
            foreach (var (side, merge, bases) in sides)
            {
                var lost = differences[next++];
                for (int i = 0; i < bases; i++) lost.IntersectWith(differences[next++]);
                // Without a common commit, every file of a side is a change.
                if (bases == 0 && lost.Count != 0) lost.IntersectWith((await FilesAsync(side, token)).Keys);
                found.AddRange(lost.Select(path => (path, merge)));
            }
        }
        return found;
    }

    // A merge also made a change of its own if the result differs from every parent. A rename also removes the old name.
    private static IEnumerable<IGrouping<(string Commit, string Path), GitChange>> Own(List<GitChange> changes, Dictionary<string, int> parents) => changes
        .SelectMany(change => change.OldPath == null || change.Copied ? new[] { change } : [change, change with { Path = change.OldPath, OldPath = null, Kind = EntryKind.Other }])
        .GroupBy(change => (change.Commit, change.Path)).Where(group => group.DistinctBy(change => change.Parent).Count() == parents[group.Key.Commit]);

    /// <summary>
    /// The files that the entries name. An entry of this range stands for the file that had its content, and not for another
    /// one that used the same path before. If no version has the content, it stands for every file with this path.
    /// </summary>
    private async Task<List<AgentMark>> MarksAsync(GitRepository.Objects objects, IEnumerable<ProvenanceEntry> entries, HashSet<ProvenanceEntry> known, LaterNames names,
        List<GitChange> changes, CancellationToken token)
    {
        var versions = changes.SelectMany(change => new[] { (Path: change.OldPath ?? change.Path, Kind: change.OldKind, Id: change.Before, Since: change.Parent), (Path: change.Path, Kind: change.Kind, Id: change.After, Since: change.Commit) })
            .Where(version => names.Has(version.Path) && version.Id.Any(c => c != '0')).ToLookup(version => version.Path, StringComparer.Ordinal);
        var marks = new List<AgentMark>();
        foreach (var entry in entries)
        {
            int count = marks.Count;
            if (!known.Contains(entry))
                foreach (var (path, kind, id, since) in versions[entry.Path])
                    if (kind == entry.Kind && await HashAsync(objects, kind, id, token) == entry.Sha256) marks.Add(new(path, entry.Agent, null, since));
            if (marks.Count == count) marks.Add(new(entry.Path, entry.Agent, null, null));
        }
        return marks;
    }

    /// <summary>
    /// The entries of the last commit and of the target, and all that count as a review: the target already has them, or a
    /// commit without an agent added them. An agent that writes a review into the file by itself would else pass.
    /// </summary>
    private async Task<(HashSet<ProvenanceEntry> Entries, HashSet<ProvenanceEntry> Known, HashSet<ProvenanceEntry> Accepted, bool Ignored)> EntriesAsync(GitRepository.Objects objects,
        Dictionary<string, GitFile> files, List<Dictionary<string, GitFile>> old,
        List<GitChange> changes, Dictionary<string, string> agents, Dictionary<string, int> parents, CancellationToken token)
    {
        HashSet<ProvenanceEntry> entries = [];
        if (files.TryGetValue(ProvenanceFile.Path, out var file))
        {
            if (file.Kind != EntryKind.File) throw new InvalidDataException($"{ProvenanceFile.Path} must be an ordinary file.");
            entries = ProvenanceFile.Parse(await objects.ReadAsync(file.Id, ProvenanceFile.MaxBytes, token)
                ?? throw new InvalidDataException($"{ProvenanceFile.Path} is larger than 8 MiB. Remove entries of old versions."));
        }
        var known = new HashSet<ProvenanceEntry>();
        bool ignored = false;
        foreach (var version in old)
        {
            if (!version.TryGetValue(ProvenanceFile.Path, out var before)) continue;
            // Refusing here would leave no way to repair the file.
            if (await VersionAsync(objects, before.Kind, before.Id, token) is { } valid) known.UnionWith(valid);
            else ignored = true;
        }
        var accepted = known.ToHashSet();
        if (squashed) accepted.UnionWith(entries);
        foreach (var commit in Own(changes, parents).Where(group => group.Key.Path == ProvenanceFile.Path && !agents.ContainsKey(group.Key.Commit)))
        {
            if (accepted.IsSupersetOf(entries)) break;
            var added = await VersionAsync(objects, commit.First().Kind, commit.First().After, token);
            if (added == null) continue;
            added = [.. added];
            foreach (var change in commit)
                if (change.OldPath == null && await VersionAsync(objects, EntryKind.File, change.Before, token) is { } parent) added.ExceptWith(parent);
            accepted.UnionWith(added);
        }
        return (entries, known, accepted, ignored);
    }

    // The entries of an older version, or null if there is no valid file.
    private async Task<HashSet<ProvenanceEntry>?> VersionAsync(GitRepository.Objects objects, EntryKind kind, string id, CancellationToken token)
    {
        if (kind != EntryKind.File || id.All(c => c == '0')) return null;
        if (_versions.TryGetValue(id, out var known)) return known;
        if (_versions.Count == MaxVersions) throw new InvalidDataException($"More than {MaxVersions:N0} versions of {ProvenanceFile.Path}. Choose a newer first version.");
        // An object that Git cannot read stops the check. A wrong file from another time does not.
        if (await objects.ReadAsync(id, ProvenanceFile.MaxBytes, token) is { } content)
            try { known = ProvenanceFile.Parse(content); }
            catch (InvalidDataException) { }
        return _versions[id] = known;
    }

    /// <summary>
    /// SHA-256 of the committed bytes, which are the target for a link. A submodule has no content here, so its commit ID
    /// counts. Two kinds can have the same hash, so compare the kind too.
    /// </summary>
    private async Task<string> HashAsync(GitRepository.Objects objects, EntryKind kind, string id, CancellationToken token)
    {
        if (_hashes.TryGetValue((kind, id), out string? known)) return known;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (kind == EntryKind.Submodule) hash.AppendData(Encoding.ASCII.GetBytes(id));
        else await objects.CopyAsync(id, piece => hash.AppendData(piece.Span), token);
        return _hashes[(kind, id)] = Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
