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
        }
        foreach (var (old, now) in pairs.OrderBy(pair => pair.New ?? pair.Old, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            await FileAsync(old, now, token);
        }
        foreach (string root in Roots(before).Union(Roots(after), StringComparer.Ordinal).Order(StringComparer.Ordinal)) await RepositoryAsync(root, token);
        return new(before.Label, after.Label, _files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray(), _unchanged, _skipped);

        static List<string> Paths(ReviewSource source) => source.Files.Keys.Where(path => ReviewSource.Kind(path) != FileKind.ObjectRepository).ToList();
    }

    /// <summary>
    /// Pairs a missing file with a new one if both have the same activities, or if only the folder differs. A
    /// workflow has its name inside too, so the content of a renamed file is never completely equal.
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
            Pair(file => file.Path[(file.Path.LastIndexOf('/') + 1)..]);

            void Pair<TKey>(Func<(string Path, (int, int) Content), TKey> key) where TKey : notnull
            {
                var candidates = now.Where(file => fresh.Contains(file.Path)).ToLookup(key);
                foreach (var group in old.Where(file => missing.Contains(file.Path)).GroupBy(key).ToArray())
                    if (group.Take(2).ToArray() is [var one] && candidates[group.Key].Take(2).ToArray() is [var other])
                    {
                        pairs.Add((one.Path, other.Path));
                        missing.Remove(one.Path);
                        fresh.Remove(other.Path);
                    }
            }
        }
        pairs.AddRange(missing.Select(path => ((string?)path, (string?)null)));
        pairs.AddRange(fresh.Select(path => ((string?)null, (string?)path)));
        return pairs;

        static (int, int)? Content(WorkflowTree tree)
        {
            var hash = new HashCode();
            foreach (var node in tree.Nodes) hash.Add(HashCode.Combine(node.Type, node.DisplayName, node.Slot, ValueDiff.Hash(node.Properties)));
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
        return await before.ReadAsync(old, token) is { } first && await after.ReadAsync(now, token) is { } second && first.AsSpan().SequenceEqual(second);
    }

    private static IEnumerable<string> Roots(ReviewSource source) => source.Files.Keys.Where(path => ReviewSource.Kind(path) == FileKind.ObjectRepository)
        .Select(path => path[..(("/" + path).IndexOf("/" + Repository, StringComparison.Ordinal) + Repository.Length)]).Distinct(StringComparer.Ordinal);

    private async Task RepositoryAsync(string root, CancellationToken token)
    {
        var (old, now) = (Below(before), Below(after));
        bool same = old.Count == now.Count;
        foreach (string path in old)
            if (same) same = after.Files.ContainsKey(path) && await SameAsync(path, path, token);
        if (same) return;

        int skipped = _skipped.Count;
        var first = await ObjectsAsync(before, old);
        var second = await ObjectsAsync(after, now);
        if (_skipped.Count > skipped) return;
        string label = root.TrimEnd('/');
        var status = old.Count == 0 ? FileStatus.Added : now.Count == 0 ? FileStatus.Removed : FileStatus.Changed;
        var changes = now.Count == 0 ? [] : ObjectRepository.Compare(first, second);
        if (status == FileStatus.Changed && changes.Count == 0) _unchanged.Add(label);
        else _files.Add(new(FileKind.ObjectRepository, status, label, null, status == FileStatus.Changed ? null : (now.Count == 0 ? first : second).Count, changes));

        List<string> Below(ReviewSource source) => source.Files.Keys.Where(path => path.StartsWith(root, StringComparison.Ordinal)).ToList();

        async Task<List<RepositoryObject>> ObjectsAsync(ReviewSource source, List<string> paths)
        {
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                // Read each file alone first, so that a problem names the right one.
                string? text = await SafeAsync(source, path, true, text =>
                {
                    if (path.EndsWith("/.metadata", StringComparison.Ordinal)) JsonValues.Read(text);
                    else if (text.AsSpan().TrimStart().StartsWith("<")) XamlObjectReader.Read(text);
                    return text;
                }, token);
                if (text != null) texts[path[root.Length..]] = text;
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
