namespace Super.Data.Activities;

/// <summary>Reads the rows of a Parquet file. Needs the current page of each column, not the whole row group.</summary>
internal sealed class ParquetSource : RowSource
{
    private readonly SchemaNode[] _nodes;
    private readonly ColumnType[] _types;
    private readonly bool[] _asText;
    private readonly ColumnCursor?[] _cursors;
    private PageBudget _budget = new();
    private int _group = -1;
    private long _left;

    internal ParquetSource(string path, IEnumerable<string>? columns = null, IEnumerable<string>? textColumns = null, bool allText = false, CancellationToken cancellation = default)
    {
        File = new(path, cancellation);
        try
        {
            Metadata = ParquetMetadata.Read(File);
            var names = Metadata.Root.Nodes.Select(node => node.Name).ToArray();
            _nodes = [.. Select(names, columns).Select(index => Metadata.Root.Nodes[index])];
            var text = (textColumns ?? []).ToHashSet(StringComparer.Ordinal);
            foreach (var name in text)
                if (!names.Contains(name)) throw new ArgumentException($"The file has no column '{name}'. Names are case-sensitive.");
            _asText = [.. _nodes.Select(node => allText || text.Contains(node.Name))];
            var types = FileTypes.Read(Metadata.Properties.GetValueOrDefault(ParquetMetadata.TypesKey));
            _types = [.. _nodes.Select(node => node.IsLeaf && !node.Repeated ? types.Restore(node.Name, ParquetTypes.Read(node), FileTypes.Parquet) : new(ColumnKind.Json))];
            Fields = [.. _nodes.Select((node, index) => new DataField(node.Name, _asText[index] ? new(ColumnKind.String) : _types[index], node.Optional))];
            _cursors = new ColumnCursor?[Metadata.Leaves.Count];
        }
        catch (Exception error) when (error.GetType() != typeof(ArgumentException) && FileProblem.Describes(error))
        {
            File.Dispose();
            throw FileProblem.InFile(error);
        }
        catch
        {
            File.Dispose();
            throw;
        }
    }

    internal ParquetMetadata Metadata { get; }

    private protected override long ReadRow(object?[] row)
    {
        while (_left == 0)
        {
            if (_group >= 0 && _cursors.Any(cursor => cursor is { HasEntry: true })) throw new InvalidDataException("has more values than rows");
            if (++_group >= Metadata.Groups.Count) return -1;
            _left = Metadata.Groups[_group].Rows;
            _budget = new();
            foreach (var node in _nodes) Open(node);
        }
        _left--;
        long size = 0;
        for (int i = 0; i < _nodes.Length; i++)
        {
            var node = _nodes[i];
            object? value;
            try
            {
                if (!node.IsLeaf || node.Repeated)
                {
                    File.Cancellation.ThrowIfCancellationRequested();
                    using var json = new JsonText();
                    Assemble(node, json);
                    string text = json.Finish();
                    value = text == "null" ? null : text;
                }
                else
                {
                    var cursor = _cursors[node.Leaf]!;
                    if (!cursor.HasEntry) throw new InvalidDataException("has fewer values than rows");
                    if (cursor.HasValue) value = cursor.Take(_types[i], _asText[i]);
                    else
                    {
                        value = null;
                        cursor.Advance();
                    }
                }
            }
            catch (Exception error) when (error is FormatException or OverflowException) { throw FileProblem.InColumn(error, node.Name); }
            row[i] = value;
            size += Bytes(value);
        }
        return size;
    }

    private void Open(SchemaNode node)
    {
        if (node.IsLeaf) _cursors[node.Leaf] = new(File, node, Metadata.Groups[_group].Columns[node.Leaf], Metadata.End, _budget);
        else foreach (var child in node.Nodes) Open(child);
    }

    private ColumnCursor First(SchemaNode node)
    {
        while (!node.IsLeaf) node = node.Nodes[0];
        return _cursors[node.Leaf]!;
    }

    // Writes one value of a nested column as JSON. The levels of the first leaf tell which parts exist,
    // as the Dremel paper describes. A part that is missing takes one entry in every leaf below it.
    private void Assemble(SchemaNode node, JsonText json)
    {
        var first = First(node);
        if (!first.HasEntry) throw new InvalidDataException("has fewer values than rows");
        if (node.Repeated)
        {
            json.StartList();
            if (first.Definition < node.MaxDefinition) Skip(node);
            else
                do Content(node, json);
                while (first.HasEntry && first.Repetition == node.MaxRepetition);
            json.EndList();
        }
        else if (first.Definition < node.MaxDefinition)
        {
            Skip(node);
            json.Null();
        }
        else Content(node, json);
    }

    private void Skip(SchemaNode node)
    {
        if (node.IsLeaf) _cursors[node.Leaf]!.Advance();
        else foreach (var child in node.Nodes) Skip(child);
    }

    private void Content(SchemaNode node, JsonText json)
    {
        if (node.IsLeaf)
        {
            var type = ParquetTypes.Read(node);
            json.Value((string)_cursors[node.Leaf]!.Take(type, asText: true), type.Kind);
            return;
        }
        bool map = node.Logical == 2 || node.Logical == 0 && node.Converted is 1 or 2, list = node.Logical == 3 || node.Logical == 0 && node.Converted == 3;
        if (node.Nodes is [{ Repeated: true } entries])
        {
            if (map && entries.Nodes is [{ IsLeaf: true, Repeated: false } key, _] && ParquetTypes.Read(key).Kind == ColumnKind.String)
            {
                Map(entries, key, json);
                return;
            }
            if (list || map)
            {
                // A JSON object needs text keys, so another map is a list of its entries.
                // The repeated group is only a wrapper, except in files of old writers.
                bool wrapper = list && !entries.IsLeaf && entries.Nodes.Length == 1 && entries.Name != "array" && entries.Name != node.Name + "_tuple";
                if (wrapper) Wrapped(entries, json);
                else Assemble(entries, json);
                return;
            }
        }
        json.StartObject();
        foreach (var child in node.Nodes)
        {
            json.Name(child.Name);
            Assemble(child, json);
        }
        json.EndObject();
    }

    private void Wrapped(SchemaNode entries, JsonText json)
    {
        json.StartList();
        var first = First(entries);
        if (first.Definition < entries.MaxDefinition) Skip(entries);
        else
            do Assemble(entries.Nodes[0], json);
            while (first.HasEntry && first.Repetition == entries.MaxRepetition);
        json.EndList();
    }

    private void Map(SchemaNode entries, SchemaNode key, JsonText json)
    {
        json.StartObject();
        var first = _cursors[key.Leaf]!;
        if (first.Definition < entries.MaxDefinition) Skip(entries);
        else
            do
            {
                json.Name((string)first.Take(new(ColumnKind.String), asText: true));
                Assemble(entries.Nodes[1], json);
            }
            while (first.HasEntry && first.Repetition == entries.MaxRepetition);
        json.EndObject();
    }
}
