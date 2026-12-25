namespace Super.Cli.Provenance;

/// <summary>
/// Follows files to their later names in a range of commits. Git reports no rename if the new name existed before. So a
/// file that gets exactly the content of another one, which the same commit removes, counts as its later name too.
/// </summary>
internal sealed class LaterNames
{
    private readonly ILookup<string, string> _renames;
    private readonly ILookup<string, (string, int, string)> _removed;
    private readonly ILookup<(string, int, string), string> _receivers;

    internal LaterNames(List<GitChange> changes)
    {
        _renames = changes.Where(change => change.OldPath != null).ToLookup(change => change.OldPath!, change => change.Path, StringComparer.Ordinal);
        var removed = changes.Where(change => change.OldPath != null ? !change.Copied : change.After.All(c => c == '0'))
            .Select(change => (Path: change.OldPath ?? change.Path, Content: (change.Commit, change.Parent, change.Before))).ToList();
        var contents = removed.Select(change => change.Content).ToHashSet();
        _receivers = changes.Where(change => contents.Contains((change.Commit, change.Parent, change.After))).ToLookup(change => (change.Commit, change.Parent, change.After), change => change.Path);
        _removed = removed.Where(change => _receivers.Contains(change.Content)).ToLookup(change => change.Path, change => change.Content, StringComparer.Ordinal);
    }

    internal bool Has(string path) => _renames.Contains(path) || _removed.Contains(path);

    /// <summary>Adds files and all their later names to the origins. A name that is there already keeps its origin.</summary>
    internal void Follow(Dictionary<string, (string Agent, string? Commit)> origins, IEnumerable<(string Path, string Agent, string? Commit)> files)
    {
        // Branches run at the same time, so the order of the commits does not say which name came first.
        var open = new Queue<string>();
        foreach (var (path, agent, commit) in files)
            if (origins.TryAdd(path, (agent, commit))) open.Enqueue(path);
        var done = new HashSet<(string, int, string)>();
        while (open.TryDequeue(out string? path))
            foreach (string next in _renames[path].Concat(_removed[path].Where(done.Add).SelectMany(content => _receivers[content])))
                if (origins.TryAdd(next, origins[path])) open.Enqueue(next);
    }
}
