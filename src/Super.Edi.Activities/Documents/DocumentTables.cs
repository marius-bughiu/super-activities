using System.Data;
using System.Globalization;

namespace Super.Edi.Activities;

/// <summary>The tables of a document. Without a map there is one row per value, with a map one table per loop.</summary>
internal static class DocumentTables
{
    internal const string Interchanges = "Interchanges", Elements = "Elements";
    private const string Interchange = EdiMap.Interchange, Reference = EdiMap.Reference;

    internal static DataSet Write(EdiDocument document, CancellationToken cancellation = default)
    {
        var interchanges = new DataTable(Interchanges)
        {
            Columns =
            {
                { Interchange, typeof(int) }, { "ElementSeparator", typeof(string) }, { "ComponentSeparator", typeof(string) }, { "SegmentTerminator", typeof(string) },
                { "RepetitionSeparator", typeof(string) }, { "ReleaseCharacter", typeof(string) }, { "DecimalMark", typeof(string) }, { "Una", typeof(bool) },
                { "UnaLineBreak", typeof(string) }, { "LineBreak", typeof(string) }, { "EndsWithLineBreak", typeof(bool) }
            }
        };
        var elements = new DataTable(Elements)
        {
            Columns =
            {
                { Interchange, typeof(int) }, { Reference, typeof(string) }, { "Segment", typeof(int) }, { "SegmentId", typeof(string) },
                { "Element", typeof(int) }, { "Repetition", typeof(int) }, { "Component", typeof(int) }, { "Value", typeof(string) }
            }
        };
        elements.BeginLoadData();
        for (int at = 0; at < document.Interchanges.Count; at++)
        {
            var one = document.Interchanges[at];
            var used = one.Delimiters;
            interchanges.Rows.Add(at + 1, used.Element.ToString(), used.Component.ToString(), used.Segment.ToString(), Text(used.Repetition), Text(used.Release),
                used.Decimal.ToString(), used.HasUna, used.UnaLineBreak, used.LineBreak, used.EndsWithLineBreak);
            Add(at, null, one.Header);
            foreach (var segment in one.Segments) Add(at, null, segment);
            foreach (var group in one.Groups)
            {
                Add(at, null, group.Header);
                foreach (var transaction in group.Transactions)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Add(at, transaction.Reference, transaction.Header);
                    foreach (var segment in transaction.Segments) Add(at, transaction.Reference, segment);
                    Add(at, transaction.Reference, transaction.Trailer);
                }
                Add(at, null, group.Trailer);
            }
            Add(at, null, one.Trailer);
        }
        elements.EndLoadData();
        return new DataSet("Edi") { Tables = { interchanges, elements } };

        static object Text(char? value) => value is { } one ? one.ToString() : DBNull.Value;

        void Add(int interchange, string? reference, Segment? segment)
        {
            if (segment is null) return;
            if (segment.Elements.Count == 0) Row(0, 0, 0, null);
            for (int element = 0; element < segment.Elements.Count; element++)
            {
                var repetitions = segment.Elements[element].Repetitions;
                for (int repetition = 0; repetition < repetitions.Count; repetition++)
                    for (int component = 0; component < repetitions[repetition].Length; component++)
                        Row(element + 1, repetition + 1, component + 1, repetitions[repetition][component]);
            }

            void Row(int element, int repetition, int component, string? value)
            {
                if (elements.Rows.Count >= Limits.TableRows) throw TooManyRows();
                elements.Rows.Add(interchange + 1, reference, segment.Number, segment.Id, element, repetition, component, value);
            }
        }
    }

    /// <summary>Reads the tables that Write creates. The rows keep their order, and the columns Reference are not used.</summary>
    internal static EdiDocument Read(DataSet tables, EdiFormat format)
    {
        var elements = tables.Tables[Elements] ?? throw new InvalidDataException("Tables has no table Elements. To build from the tables of a map, set Header.");
        var delimiters = new Dictionary<int, Delimiters>();
        if (tables.Tables[Interchanges] is { } interchanges)
        {
            var row = new Reader(interchanges);
            var standard = Delimiters.Default(format);
            while (row.Next())
            {
                var one = new Delimiters(row.Character("ElementSeparator") ?? standard.Element, row.Character("ComponentSeparator") ?? standard.Component,
                    row.Character("SegmentTerminator") ?? standard.Segment)
                {
                    Repetition = row.Character("RepetitionSeparator"), Release = row.Character("ReleaseCharacter"),
                    Decimal = row.Character("DecimalMark") ?? standard.Decimal, HasUna = row.Flag("Una"), UnaLineBreak = row.Break("UnaLineBreak"),
                    LineBreak = row.Break("LineBreak"), EndsWithLineBreak = row.Flag("EndsWithLineBreak")
                };
                if (!delimiters.TryAdd(row.Number(Interchange), one)) throw row.Error("repeats the number of an interchange");
            }
        }
        return DocumentBuilder.From(format, Segments());

        IEnumerable<(Segment, Delimiters)> Segments()
        {
            var row = new Reader(elements);
            (int Interchange, int Number, string Id) current = default;
            List<List<List<string>>> values = [];
            bool any = false;
            while (row.Next())
            {
                var next = (row.Number(Interchange), row.Number("Segment"), row.Text("SegmentId") ?? "");
                if (any && next != current)
                {
                    yield return Finish();
                    values = [];
                }
                (current, any) = (next, true);
                var (element, repetition, component) = (row.Number("Element"), row.Number("Repetition"), row.Number("Component"));
                if (element == 0) continue;
                // Rows that were removed leave an empty value, so that no value moves to another position.
                if (element > 1_000_000 || repetition > 1_000_000 || component > 1_000_000 || Math.Min(repetition, component) < 1
                    || values.Count > element || values.Count == element && (values[^1].Count > repetition || values[^1].Count == repetition && values[^1][^1].Count >= component))
                    throw row.Error("has a position that is not valid, or that is not after the row before it");
                int repetitions = values.Count == element ? values[^1].Count : 0, components = repetitions == repetition ? values[^1][^1].Count : 0;
                if ((long)element - values.Count + repetition - repetitions + component - components > 10_000) throw row.Error("leaves out more than 10000 values");
                while (values.Count < element) values.Add([[""]]);
                while (values[^1].Count < repetition) values[^1].Add([""]);
                var last = values[^1][^1];
                while (last.Count < component) last.Add("");
                last[^1] = row.Text("Value") ?? "";
            }
            if (any) yield return Finish();

            (Segment, Delimiters) Finish() => (new Segment(current.Number, current.Id, values.Select(one => new Element(one.Select(part => part.ToArray()).ToArray())).ToArray()),
                delimiters.TryGetValue(current.Interchange, out var found) ? found : Delimiters.Default(format));
        }
    }

    /// <summary>Creates a table for every transaction type and loop. Key and ParentKey connect the rows.</summary>
    internal static DataSet Write(EdiDocument document, EdiMap[] maps, CancellationToken cancellation = default)
    {
        var result = new DataSet("Edi");
        var tables = new Dictionary<MapLevel, DataTable>();
        foreach (var map in maps) Create(map.Root, root: true);
        int key = 0;
        for (int at = 0; at < document.Interchanges.Count; at++)
            foreach (var transaction in document.Interchanges[at].Groups.SelectMany(one => one.Transactions))
                if (transaction.Mapped is var (map, item))
                {
                    cancellation.ThrowIfCancellationRequested();
                    Add(map.Root, item, [at + 1, transaction.Reference]);
                }
        return result;

        void Create(MapLevel level, bool root)
        {
            var table = tables[level] = result.Tables.Add(level.Name);
            table.Columns.Add(EdiMap.Key, typeof(int));
            if (root) table.Columns.AddRange([new DataColumn(Interchange, typeof(int)), new DataColumn(Reference, typeof(string))]);
            else table.Columns.Add(EdiMap.ParentKey, typeof(int));
            foreach (var field in level.Fields) table.Columns.Add(field, typeof(string));
            foreach (var loop in level.Loops) Create(loop, root: false);
        }

        void Add(MapLevel level, MapItem item, object[] parent)
        {
            if (key >= Limits.TableRows) throw TooManyRows();
            int own = ++key;
            tables[level].Rows.Add([own, .. parent, .. item.Fields.Select(one => (object?)one ?? DBNull.Value)]);
            for (int loop = 0; loop < level.Loops.Count; loop++)
                foreach (var child in item.Loops[loop]) Add(level.Loops[loop], child, [own]);
        }
    }

    /// <summary>Reads the tables of one map. Every row of the first table is a transaction.</summary>
    internal static List<MapItem> Read(DataSet tables, EdiMap map)
    {
        return Rows(map.Root, null).Select(one => one.Item).ToList();

        List<(string? Parent, MapItem Item)> Rows(MapLevel level, HashSet<string>? parents)
        {
            var items = new List<(string? Parent, MapItem Item)>();
            if (tables.Tables[level.Name] is not { } table)
                return parents is null ? throw new InvalidDataException($"Tables has no table {level.Name}, which the map needs.") : items;
            var row = new Reader(table);
            foreach (DataColumn column in table.Columns)
                if (!level.Fields.Contains(column.ColumnName, StringComparer.OrdinalIgnoreCase)
                    && column.ColumnName is not (EdiMap.Key or EdiMap.ParentKey or Interchange or Reference))
                    throw new InvalidDataException($"The table {level.Name} has the column {column.ColumnName}, which the map does not have.");
            var keys = new Dictionary<string, MapItem>();
            bool hasLoops = level.Loops.Any(loop => tables.Tables[loop.Name] is not null);
            while (row.Next())
            {
                var item = new MapItem(level);
                for (int field = 0; field < level.Fields.Count; field++) item.Fields[field] = row.Text(level.Fields[field]);
                var parent = parents is null ? null : row.Text(EdiMap.ParentKey);
                if (parents is not null && (parent is null || !parents.Contains(parent))) throw row.Error("has a ParentKey that is not a Key of the table above it");
                if (hasLoops && (row.Text(EdiMap.Key) is not { } key || !keys.TryAdd(key, item))) throw row.Error("has no Key, or a Key that occurs twice");
                items.Add((parent, item));
            }
            var known = keys.Keys.ToHashSet();
            for (int loop = 0; loop < level.Loops.Count; loop++)
                foreach (var (parent, child) in Rows(level.Loops[loop], known)) keys[parent!].Loops[loop].Add(child);
            return items;
        }
    }

    private static InvalidDataException TooManyRows() =>
        new($"The tables would have more than {Limits.TableRows} rows. Use a map with ignoreUnmapped, or split the input with Split EDI Interchange.");

    /// <summary>Reads cells by their column name and describes a wrong one without its value.</summary>
    private sealed class Reader
    {
        private readonly DataTable _table;
        private int _row = -1;

        internal Reader(DataTable table) => _table = table;

        internal bool Next()
        {
            while (++_row < _table.Rows.Count)
                if (_table.Rows[_row].RowState != DataRowState.Deleted) return true;
            return false;
        }

        internal string? Text(string column)
        {
            if (!_table.Columns.Contains(column)) return null;
            return _table.Rows[_row][column] switch
            {
                DBNull or null => null,
                string text => text,
                char one => one.ToString(),
                float or double when Convert(_table.Rows[_row][column]) is { } number => number,
                byte or sbyte or short or ushort or int or uint or long or ulong or decimal => ((IFormattable)_table.Rows[_row][column]).ToString(null, CultureInfo.InvariantCulture),
                _ => throw Error($"has a value in {column} that is not a text or a number. Format dates and truth values as text first")
            };

            static string? Convert(object value)
            {
                try { return System.Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture); }
                catch (OverflowException) { return null; }
            }
        }

        internal int Number(string column) => int.TryParse(Text(column), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value : throw Error($"needs a whole number in {column}");

        internal bool Flag(string column) => _table.Columns.Contains(column) && _table.Rows[_row][column] switch
        {
            DBNull => false, bool value => value, _ => throw Error($"needs True or False in {column}")
        };

        internal char? Character(string column) => Text(column) switch { null or "" => null, [var one] => one, _ => throw Error($"needs one character in {column}") };

        internal string Break(string column) => Text(column) switch
        {
            null => "", ("" or "\r" or "\n" or "\r\n") and var text => text, _ => throw Error($"needs a line break or nothing in {column}")
        };

        internal InvalidDataException Error(string message) => new($"Row {_row + 1} of the table {_table.TableName} {message}.");
    }
}
