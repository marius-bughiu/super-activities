using System.Text;
using System.Text.Json;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>Compares the workflow files of two versions. It holds the trees of one file at a time.</summary>
internal sealed class Comparison(ReviewSource before, ReviewSource after)
{
    private const string Repository = ".objects/";
    private readonly List<FileDiff> _files = [];
    private readonly List<string> _unchanged = [];
    private readonly List<Unreadable> _skipped = [];

    internal async Task<DiffReport> RunAsync(CancellationToken token)
    {
        if (before.Files.Count + after.Files.Count == 0) throw new InvalidDataException("No XAML workflow, project.json or Object Repository in either version.");
        var pairs = new List<(string? Old, string? New)>();
        // The Object Repository is a folder of the project, so it moves with it.
        var roots = Roots(before).Intersect(Roots(after), StringComparer.Ordinal).Select(root => (Old: root, New: root)).ToList();
        if (before.IsFile && after.IsFile)
        {
            var (old, now) = (before.Files.Keys.Single(), after.Files.Keys.Single());
            if (ReviewSource.Kind(old) != ReviewSource.Kind(now)) throw new InvalidDataException("Compare two files of the same kind.");
            pairs.Add((old, now));
        }
        else
        {
            var (first, second) = (Paths(before), Paths(after));
            pairs.AddRange(first.Intersect(second, StringComparer.Ordinal).Select(path => ((string?)path, (string?)path)));
            pairs.AddRange(await RenamesAsync(first.Except(second, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal),
                second.Except(first, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal), token));
            var gone = Roots(before).Except(Roots(after), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            var fresh = Roots(after).Except(Roots(before), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            foreach (var (old, now) in pairs)
            {
                if (old == null || now == null || ReviewSource.Kind(now) != FileKind.Project) continue;
                var (from, to) = (Folder(old) + Repository, Folder(now) + Repository);
                if (!gone.Contains(from) || !fresh.Contains(to)) continue;
                roots.Add((from, to));
                gone.Remove(from);
                fresh.Remove(to);
            }
            roots.AddRange(gone.Concat(fresh).Select(root => (root, root)));
        }
        foreach (var (old, now) in pairs.OrderBy(pair => pair.New ?? pair.Old, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            await FileAsync(old, now, token);
        }
        foreach (var (old, now) in roots.OrderBy(root => root.New, StringComparer.Ordinal)) await RepositoryAsync(old, now, token);
        return new(before.Label, after.Label, _files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray(), _unchanged, _skipped);

        static List<string> Paths(ReviewSource source) => source.Files.Keys.Where(path => ReviewSource.Kind(path) != FileKind.ObjectRepository).ToList();
    }

    /// <summary>The folder of a file with a slash at the end, or empty.</summary>
    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];

    /// <summary>
    /// Pairs a missing file with a new one if both have the same activities, if their project moved, or if only the
    /// folder differs. A workflow has its name inside too, so the content of a renamed file is never completely equal.
    /// </summary>
    private async Task<List<(string?, string?)>> RenamesAsync(HashSet<string> missing, HashSet<string> fresh, CancellationToken token)
    {
        var pairs = new List<(string?, string?)>();
        if (missing.Count > 0 && fresh.Count > 0)
        {
            var old = new List<(string Path, (int, int) Content)>();
            var now = new List<(string Path, (int, int) Content)>();
            foreach (var (source, paths, list) in new[] { (before, missing, old), (after, fresh, now) })
                foreach (string path in paths.Where(path => ReviewSource.Kind(path) == FileKind.Workflow))
                {
                    var content = await SafeAsync(source, path, report: false, text => Content(WorkflowTree.Parse(text)), token);
                    list.Add((path, content ?? (0, path.GetHashCode(StringComparison.Ordinal))));
                }
            Pair(file => file.Content);
            Projects();
            // The name of a project says more than the name of a workflow, which can be Main.xaml in all of them.
            await NamedProjectsAsync();
            Pair(file => file.Path[(file.Path.LastIndexOf('/') + 1)..]);
            Projects();

            void Add(string one, string other)
            {
                pairs.Add((one, other));
                missing.Remove(one);
                fresh.Remove(other);
            }

            void Pair<TKey>(Func<(string Path, (int, int) Content), TKey> key) where TKey : notnull
            {
                var candidates = now.Where(file => fresh.Contains(file.Path)).ToLookup(key);
                foreach (var group in old.Where(file => missing.Contains(file.Path)).GroupBy(key).ToArray())
                    if (group.Take(2).ToArray() is [var one] && candidates[group.Key].Take(2).ToArray() is [var other])
                        Add(one.Path, other.Path);
            }

            // The files with the same path below both projects belong together too.
            void Project(string one, string other)
            {
                Add(one, other);
                var (from, to) = (Folder(one), Folder(other));
                foreach (string path in missing.Where(path => path.StartsWith(from, StringComparison.Ordinal) && fresh.Contains(to + path[from.Length..])).ToArray())
                    Add(path, to + path[from.Length..]);
            }

            // Every project.json has the same name. The folders that the workflows left and reached say which ones belong together.
            void Projects()
            {
                var (first, second) = (Manifests(missing), Manifests(fresh));
                var moves = new HashSet<(string Old, string New)>();
                foreach (var (one, other) in pairs)
                    for (string folder = Folder(one!); ; folder = Folder(folder.TrimEnd('/')))
                    {
                        // The nearest project counts, and the path below it must be the same.
                        if (first.ContainsKey(folder))
                        {
                            string rest = one![folder.Length..];
                            if (("/" + other).EndsWith("/" + rest, StringComparison.Ordinal) && second.ContainsKey(other![..^rest.Length])) moves.Add((folder, other[..^rest.Length]));
                            break;
                        }
                        if (folder.Length == 0) break;
                    }
                var (sources, targets) = (moves.ToLookup(move => move.Old, StringComparer.Ordinal), moves.ToLookup(move => move.New, StringComparer.Ordinal));
                foreach (var (from, to) in moves)
                {
                    // A project inside another one can be paired already.
                    if (sources[from].Count() == 1 && targets[to].Count() == 1 && missing.Contains(first[from]) && fresh.Contains(second[to])) Project(first[from], second[to]);
                }
            }

            async Task NamedProjectsAsync()
            {
                var (first, second) = (await NamesAsync(before, missing), await NamesAsync(after, fresh));
                foreach (var group in first)
                    if (group.Take(2).ToArray() is [var one] && second[group.Key].Take(2).ToArray() is [var other] && missing.Contains(one) && fresh.Contains(other)) Project(one, other);
            }

            async Task<ILookup<string, string>> NamesAsync(ReviewSource source, HashSet<string> paths)
            {
                var names = new List<(string Name, string Path)>();
                foreach (string path in Manifests(paths).Values)
                    if (await SafeAsync(source, path, report: false, text => JsonValues.Read(text).Text("name")?.Text, token) is { Length: > 0 } name) names.Add((name, path));
                return names.ToLookup(entry => entry.Name, entry => entry.Path, StringComparer.Ordinal);
            }

            static Dictionary<string, string> Manifests(HashSet<string> paths)
            {
                var folders = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string path in paths.Where(path => ReviewSource.Kind(path) == FileKind.Project)) folders.TryAdd(Folder(path), path);
                return folders;
            }
        }
        pairs.AddRange(missing.Select(path => ((string?)path, (string?)null)));
        pairs.AddRange(fresh.Select(path => ((string?)null, (string?)path)));
        return pairs;

        static (int, int)? Content(WorkflowTree tree)
        {
            var hash = new HashCode();
            var objects = new ObjectIndex(tree.Source.Members, value => tree.Find(value) != null);
            foreach (var node in tree.Nodes) hash.Add(HashCode.Combine(node.Type, node.DisplayName, node.Slot, ValueDiff.Hash(node.Properties, objects.Shared)));
            return tree.Nodes.Count < 2 ? null : (tree.Nodes.Count, hash.ToHashCode());
        }
    }

    private async Task FileAsync(string? old, string? now, CancellationToken token)
    {
        string path = (now ?? old)!;
        if (old != null && now != null && await SameAsync(old, now, token))
        {
            if (old != now && !before.IsFile) _files.Add(new(ReviewSource.Kind(path)!.Value, FileStatus.Renamed, now, old, null, []));
            return;
        }
        var status = old == null ? FileStatus.Added : now == null ? FileStatus.Removed : old != now && !before.IsFile ? FileStatus.Renamed : FileStatus.Changed;
        string? oldPath = status == FileStatus.Renamed ? old : null;
        int skipped = _skipped.Count, count = 0;
        List<ItemChange>? changes;
        if (ReviewSource.Kind(path) == FileKind.Project)
        {
            string? first = old == null ? null : await SafeAsync(before, old, true, Valid, token);
            string? second = now == null ? null : await SafeAsync(after, now, true, Valid, token);
            if (_skipped.Count > skipped) return;
            changes = second == null ? [] : ProjectDiff.Compare(first, second);
            if (Report()) _files.Add(new(FileKind.Project, status, path, oldPath, null, changes));
        }
        else
        {
            var first = old == null ? null : await SafeAsync(before, old, true, WorkflowTree.Parse, token);
            var second = now == null ? null : await SafeAsync(after, now, true, WorkflowTree.Parse, token);
            if (_skipped.Count > skipped) return;
            count = (second ?? first)!.Nodes.Count;
            changes = second == null ? [] : WorkflowDiff.Compare(first, second);
            if (Report()) _files.Add(new(FileKind.Workflow, status, path, oldPath, status is FileStatus.Added or FileStatus.Removed ? count : null, changes));
        }

        bool Report()
        {
            if (status != FileStatus.Changed || changes.Count > 0) return true;
            _unchanged.Add(path);
            return false;
        }
        static string Valid(string text)
        {
            JsonValues.Read(text);
            return text;
        }
    }

    private async Task<bool> SameAsync(string old, string now, CancellationToken token)
    {
        if (before.Files[old] is { } id && id == after.Files[now]) return true;
        try { return await before.ReadAsync(old, token) is { } first && await after.ReadAsync(now, token) is { } second && first.AsSpan().SequenceEqual(second); }
        // The caller reads both files again and reports the reason for the one that fails.
        catch (InvalidDataException) { return false; }
    }

    private static IEnumerable<string> Roots(ReviewSource source) => source.Files.Keys.Where(path => ReviewSource.Kind(path) == FileKind.ObjectRepository)
        .Select(path => path[..(("/" + path).IndexOf("/" + Repository, StringComparison.Ordinal) + Repository.Length)]).Distinct(StringComparer.Ordinal);

    // from, to: The .objects folder in each version. It has another path if the project moved.
    private async Task RepositoryAsync(string from, string to, CancellationToken token)
    {
        var (old, now) = (Below(before, from), Below(after, to));
        bool same = old.Count == now.Count;
        foreach (string path in old)
            if (same) same = after.Files.ContainsKey(to + path) && await SameAsync(from + path, to + path, token);
        string label = to.TrimEnd('/');
        if (same)
        {
            if (from != to) _files.Add(new(FileKind.ObjectRepository, FileStatus.Renamed, label, from.TrimEnd('/'), null, []));
            return;
        }

        int skipped = _skipped.Count;
        var first = await ObjectsAsync(before, from, old);
        var second = await ObjectsAsync(after, to, now);
        if (_skipped.Count > skipped) return;
        var status = old.Count == 0 ? FileStatus.Added : now.Count == 0 ? FileStatus.Removed : from != to ? FileStatus.Renamed : FileStatus.Changed;
        var changes = now.Count == 0 ? [] : ObjectRepository.Compare(first, second);
        if (status == FileStatus.Changed && changes.Count == 0) _unchanged.Add(label);
        else _files.Add(new(FileKind.ObjectRepository, status, label, status == FileStatus.Renamed ? from.TrimEnd('/') : null,
            status == FileStatus.Added ? second.Count : status == FileStatus.Removed ? first.Count : null, changes));

        static List<string> Below(ReviewSource source, string root) =>
            source.Files.Keys.Where(path => path.StartsWith(root, StringComparison.Ordinal)).Select(path => path[root.Length..]).ToList();

        async Task<List<RepositoryObject>> ObjectsAsync(ReviewSource source, string root, List<string> paths)
        {
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                // Read each file alone first, so that a problem names the right one.
                string? text = await SafeAsync(source, root + path, true, text =>
                {
                    if (path.EndsWith(".metadata", StringComparison.Ordinal)) JsonValues.Read(text);
                    else if (text.AsSpan().TrimStart().StartsWith("<")) XamlObjectReader.Read(text);
                    return text;
                }, token);
                if (text != null) texts[path] = text;
            }
            return _skipped.Count > skipped ? [] : ObjectRepository.Read(texts);
        }
    }

    // One broken file must not hide the changes in the others. The report then says that it is incomplete.
    private async Task<T?> SafeAsync<T>(ReviewSource source, string path, bool report, Func<string, T> parse, CancellationToken token)
    {
        try
        {
            byte[] content = await source.ReadAsync(path, token) ?? throw new InvalidDataException("The file is larger than 32 MiB.");
            return parse(SourceFile.Decode(path, content).Text);
        }
        catch (Exception ex) when (Problem(ex) is { } reason)
        {
            if (report) _skipped.Add(new(path, source == before, reason));
            return default;
        }
    }

    /// <summary>A reason without any text of the file, or null for a failure of the whole command.</summary>
    internal static string? Problem(Exception ex) => ex switch
    {
        InvalidDataException => ex.Message,
        JsonException => "Invalid JSON.",
        DecoderFallbackException => "Unsupported encoding. Use UTF-8, or UTF-16 with a byte order mark.",
        _ => null
    };
}
