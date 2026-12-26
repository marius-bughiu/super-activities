using System.Data;

namespace Super.Testing.Activities;

/// <summary>Input of a comparison besides the two tables.</summary>
internal sealed class TableDiffOptions
{
    internal IEnumerable<string> KeyColumns { get; init; } = [];
    internal IEnumerable<string> IgnoredColumns { get; init; } = [];
    internal bool CheckRowOrder { get; init; }
    internal int MaxDifferences { get; init; } = 10_000;
    internal CellRules Rules { get; init; } = new();
}

/// <summary>
/// Compares two tables. Rows with the same key are a pair, and without key columns the position decides. Each row is
/// read a fixed number of times, so the time grows with the number of cells.
/// </summary>
internal sealed class TableDiff
{
    private readonly CellComparer _cells;
    private readonly TableDiffOptions _options;
    private readonly DataTable _expected, _actual;
    private readonly (DataColumn Expected, DataColumn Actual)[] _keys, _columns;

    /// <summary>Kind, RowKey, Column, Expected, Actual, ExpectedRow and ActualRow of the first differences.</summary>
    internal DataTable Differences { get; } = new("Differences")
    {
        Columns =
        {
            { "Kind", typeof(string) }, { "RowKey", typeof(string) }, { "Column", typeof(string) },
            { "Expected", typeof(object) }, { "Actual", typeof(object) },
            { "ExpectedRow", typeof(int) }, { "ActualRow", typeof(int) }
        }
    };
    internal long Count { get; private set; }
    internal int DuplicateKeys { get; private set; }

    private TableDiff(DataTable expected, DataTable actual, TableDiffOptions options)
    {
        (_expected, _actual, _options, _cells) = (expected, actual, options, new(options.Rules));
        _keys = options.KeyColumns.Select(name =>
        {
            var (left, right) = Columns(name);
            return (Found(left, name, "Expected"), Found(right, name, "Actual"));
        }).ToArray();
        var skipped = new HashSet<DataColumn>();
        foreach (var name in options.IgnoredColumns)
        {
            var (left, right) = Columns(name);
            // A typing error would otherwise stay unnoticed until the column differs.
            if (left == null && right == null) throw new ArgumentException($"IgnoredColumns: neither table has a column {name}.");
            if (left != null) skipped.Add(left);
            if (right != null) skipped.Add(right);
        }
        foreach (var (left, right) in _keys) { skipped.Add(left); skipped.Add(right); }

        var pairs = new List<(DataColumn, DataColumn)>();
        var missing = new List<DataColumn>();
        foreach (DataColumn column in expected.Columns)
        {
            if (skipped.Contains(column)) continue;
            // Names in a DataTable ignore the case unless two columns differ only in it. Use each column once.
            if (Columns(column.ColumnName).Actual is { } other && skipped.Add(other)) pairs.Add((column, other));
            else missing.Add(column);
        }
        _columns = [.. pairs];
        foreach (var column in missing) Report("MissingColumn", "", column.ColumnName);
        foreach (DataColumn column in actual.Columns)
            if (!skipped.Contains(column)) Report("ExtraColumn", "", column.ColumnName);
    }

    internal static TableDiff Compare(DataTable expected, DataTable actual, TableDiffOptions options)
    {
        var diff = new TableDiff(expected, actual, options);
        if (diff._keys.Length == 0) diff.ByPosition();
        else diff.ByKey();
        diff.Differences.AcceptChanges();
        return diff;
    }

    private static DataColumn? Column(DataTable table, string? name) =>
        name != null && table.Columns.IndexOf(name) is >= 0 and var index ? table.Columns[index] : null;

    // The columns that a name selects. A column whose exact name is in both tables is never the partner of another one.
    private (DataColumn? Expected, DataColumn? Actual) Columns(string? name)
    {
        var (left, right) = (Column(_expected, name), Column(_actual, name));
        if (left == null || right == null || left.ColumnName == right.ColumnName) return (left, right);
        return (IsIn(_actual, left) ? null : left, IsIn(_expected, right) ? null : right);

        static bool IsIn(DataTable other, DataColumn column) => Column(other, column.ColumnName)?.ColumnName == column.ColumnName;
    }

    private static DataColumn Found(DataColumn? column, string? name, string side) => column
        ?? throw new ArgumentException($"KeyColumns: the table {side} has no column {name}.");

    // A deleted row stays in the table until its changes are accepted. Reading it is an error.
    private static List<(DataRow Row, int Index)> Rows(DataTable table)
    {
        var rows = new List<(DataRow, int)>(table.Rows.Count);
        for (int i = 0; i < table.Rows.Count; i++)
            if (table.Rows[i].RowState != DataRowState.Deleted) rows.Add((table.Rows[i], i));
        return rows;
    }

    private void ByPosition()
    {
        var (left, right) = (Rows(_expected), Rows(_actual));
        for (int i = 0; i < Math.Max(left.Count, right.Count); i++)
        {
            string key = $"row {i}";
            if (i >= right.Count) Report("MissingRow", key, expectedRow: left[i].Index);
            else if (i >= left.Count) Report("ExtraRow", key, actualRow: right[i].Index);
            else Cells(left[i], right[i], key);
        }
    }

    private void ByKey()
    {
        var (left, right) = (Rows(_expected), Rows(_actual));
        var readers = _keys.Select(pair => KeyReader(pair, left, right)).ToArray();
        // Rows with the same key form a chain in their order. The first of them is in the dictionary.
        var next = new int[right.Count];
        var first = new Dictionary<object?[], int>(new KeyComparer(_cells));
        var repeated = new HashSet<object?[]>(first.Comparer);
        for (int j = right.Count - 1; j >= 0; j--)
        {
            var key = Array.ConvertAll(readers, read => read(right[j].Row, false));
            next[j] = first.TryGetValue(key, out int later) ? later : -1;
            if (next[j] >= 0) repeated.Add(key);
            first[key] = j;
        }

        var seen = new Dictionary<object?[], int>(first.Comparer);
        var keys = new object?[left.Count][];
        for (int i = 0; i < left.Count; i++)
        {
            keys[i] = Array.ConvertAll(readers, read => read(left[i].Row, true));
            if (!seen.TryAdd(keys[i], 0)) repeated.Add(keys[i]);
        }
        DuplicateKeys = repeated.Count;

        var partner = new int[left.Count];
        var used = new bool[right.Count];
        for (int i = 0; i < left.Count; i++)
        {
            partner[i] = first.TryGetValue(keys[i], out int j) ? j : -1;
            if (partner[i] < 0) continue;
            used[j] = true;
            first[keys[i]] = next[j];
        }

        var moved = _options.CheckRowOrder ? Moved(partner) : null;
        for (int i = 0; i < left.Count; i++)
        {
            string text = Text(left[i].Row, expected: true, keys[i]);
            if (partner[i] < 0)
            {
                Report("MissingRow", text, expectedRow: left[i].Index);
                continue;
            }
            var other = right[partner[i]];
            if (moved?.Contains(i) == true) Report("MovedRow", text, expectedRow: left[i].Index, actualRow: other.Index);
            Cells(left[i], other, text);
        }
        for (int j = 0; j < right.Count; j++)
        {
            if (!used[j]) Report("ExtraRow", Text(right[j].Row, expected: false, null), actualRow: right[j].Index);
        }

        // The number tells rows with the same key apart. It counts them in the table Expected.
        string Text(DataRow row, bool expected, object?[]? key)
        {
            var text = string.Join("; ", _keys.Select(pair =>
                $"{pair.Expected.ColumnName}={CellComparer.Format(row[expected ? pair.Expected : pair.Actual])}"));
            return key != null && repeated.Contains(key) ? $"{text} [{++seen[key]}]" : text;
        }
    }

    // Text becomes a number or a date only if the column has one in either table. "007" and "7" stay different otherwise.
    private Func<DataRow, bool, object?> KeyReader((DataColumn Expected, DataColumn Actual) pair,
        List<(DataRow Row, int Index)> left, List<(DataRow Row, int Index)> right)
    {
        object?[] kinds = [];
        if (_options.Rules.ConvertText)
        {
            var values = left.Select(item => item.Row[pair.Expected]).Concat(right.Select(item => item.Row[pair.Actual])).Select(_cells.Normalize).ToList();
            // A column of any type can have several kinds. Their order must not depend on the order of the rows.
            kinds = [values.Find(value => value is ExactNumber or double), values.Find(value => value is DateTime), values.Find(value => value is DateTimeOffset)];
        }
        return (row, expected) => kinds.Aggregate(_cells.Normalize(row[expected ? pair.Expected : pair.Actual]), CellComparer.Convert);
    }

    private void Cells((DataRow Row, int Index) expected, (DataRow Row, int Index) actual, string key)
    {
        foreach (var (left, right) in _columns)
        {
            var (before, after) = (expected.Row[left], actual.Row[right]);
            if (!_cells.AreEqual(before, after))
                Report("ChangedCell", key, left.ColumnName, before, after, expected.Index, actual.Index);
        }
    }

    // The longest run of pairs in the same order stays. Every other pair has moved.
    private static HashSet<int> Moved(int[] partner)
    {
        var tails = new List<int>();
        var previous = new int[partner.Length];
        for (int i = 0; i < partner.Length; i++)
        {
            if (partner[i] < 0) continue;
            int low = 0, high = tails.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (partner[tails[middle]] < partner[i]) low = middle + 1;
                else high = middle;
            }
            previous[i] = low == 0 ? -1 : tails[low - 1];
            if (low == tails.Count) tails.Add(i);
            else tails[low] = i;
        }
        var moved = Enumerable.Range(0, partner.Length).Where(i => partner[i] >= 0).ToHashSet();
        for (int i = tails.Count == 0 ? -1 : tails[^1]; i >= 0; i = previous[i]) moved.Remove(i);
        return moved;
    }

    private void Report(string kind, string key, string column = "", object? expected = null, object? actual = null,
        int? expectedRow = null, int? actualRow = null)
    {
        // Two unrelated tables can differ in every cell.
        if (++Count > _options.MaxDifferences) return;
        Differences.Rows.Add(kind, key, column, expected ?? DBNull.Value, actual ?? DBNull.Value,
            expectedRow ?? (object)DBNull.Value, actualRow ?? (object)DBNull.Value);
    }

    private sealed class KeyComparer(IEqualityComparer<object?> parts) : IEqualityComparer<object?[]>
    {
        public bool Equals(object?[]? a, object?[]? b) => a!.AsSpan().SequenceEqual(b, parts);

        public int GetHashCode(object?[] key)
        {
            var hash = new HashCode();
            foreach (var part in key) hash.Add(part, parts);
            return hash.ToHashCode();
        }
    }
}
