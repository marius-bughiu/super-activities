namespace Super.Cli.Provenance;

/// <summary>A sign that an agent wrote a file. Since is the commit of that version, or null if it can be any.</summary>
internal readonly record struct AgentMark(string Path, string Agent, string? Commit, string? Since);

/// <summary>
/// Follows files to their later names in a range of commits. Git reports no rename if the new name existed before. So a
/// file that gets exactly the content of another one, which the same commit removes, counts as its later name too.
/// </summary>
internal sealed class LaterNames
{
    private readonly Dictionary<string, int> _order;
    // By the place of a commit. A parent before the range is left out.
    private readonly int[][] _parents;
    private readonly ILookup<string, (int Commit, string[] To)> _moves;

    /// <param name="commits">Every commit comes before its parents.</param>
    internal LaterNames(List<GitCommit> commits, List<GitChange> changes)
    {
        _order = commits.Select((commit, index) => (commit.Id, index)).ToDictionary(commit => commit.Id, commit => commit.index, StringComparer.Ordinal);
        _parents = [.. commits.Select(commit => commit.Parents.Where(_order.ContainsKey).Select(parent => _order[parent]).ToArray())];
        var moves = changes.Where(change => change.OldPath != null).Select(change => (change.OldPath!, (_order[change.Commit], new[] { change.Path }))).ToList();
        var removed = changes.Where(change => change.OldPath != null ? !change.Copied : change.After.All(c => c == '0'))
            .ToLookup(change => (change.Commit, change.Parent, change.Before), change => change.OldPath ?? change.Path);
        // All removed files with the same content share one list, so that each list is followed once.
        foreach (var added in changes.GroupBy(change => (change.Commit, change.Parent, change.After), change => change.Path).Where(added => removed.Contains(added.Key)))
        {
            string[] to = [.. added];
            moves.AddRange(removed[added.Key].Select(from => (from, (_order[added.Key.Commit], to))));
        }
        _moves = moves.ToLookup(move => move.Item1, move => move.Item2, StringComparer.Ordinal);
    }

    internal bool Has(string path) => _moves.Contains(path);

    /// <summary>Adds the marked files and all their later names to the origins. A name that is there already keeps its origin.</summary>
    internal void Follow(Dictionary<string, (string Agent, string? Commit)> origins, IEnumerable<AgentMark> marks, CancellationToken token)
    {
        var open = new Queue<(string Path, string Agent, string? Commit, int Since)>();
        void Add(string path, string agent, string? commit, int since)
        {
            origins.TryAdd(path, (agent, commit));
            if (Has(path)) open.Enqueue((path, agent, commit, since));
        }
        foreach (var (path, agent, commit, since) in marks) Add(path, agent, commit, since == null ? -1 : _order.GetValueOrDefault(since, -1));

        var done = new HashSet<string[]>();
        var before = new bool[_parents.Length];
        int last = -1;
        // One path can belong to several files one after another. The mark is not on a file that left the path before. A
        // rename on another branch counts, because a merge can bring both together.
        bool IsBefore(int commit, int since)
        {
            if (since < 0 || commit <= since) return false;
            if (last != since)
            {
                Array.Clear(before);
                before[last = since] = true;
                for (int i = since; i < before.Length; i++)
                    if (before[i])
                        foreach (int parent in _parents[i]) before[parent] = true;
            }
            return before[commit];
        }
        while (open.TryDequeue(out var mark))
        {
            token.ThrowIfCancellationRequested();
            foreach (var (commit, to) in _moves[mark.Path])
                if (!done.Contains(to) && !IsBefore(commit, mark.Since) && done.Add(to))
                    foreach (string name in to) Add(name, mark.Agent, mark.Commit, commit);
        }
    }
}
