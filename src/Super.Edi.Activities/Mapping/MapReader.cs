namespace Super.Edi.Activities;

/// <summary>Assigns the segments of a transaction to the entries of a map.</summary>
internal sealed class MapReader
{
    private sealed class Frame
    {
        internal readonly MapLevel Level;
        internal readonly MapItem Item;
        internal readonly bool[] Used;
        internal int Position;

        internal Frame(MapLevel level) => (Level, Item, Used) = (level, new MapItem(level), new bool[level.Entries.Count]);
    }

    private readonly EdiMap _map;
    private readonly string _reference;
    private readonly Issues _issues;
    private readonly List<Frame> _frames = [];
    /// <summary>Depth of the outermost loop that ended without a new one, and the identifier of the segment that ended it.</summary>
    private (int Depth, string Id) _ended = (int.MaxValue, "");

    private MapReader(EdiMap map, string reference, Issues issues) => (_map, _reference, _issues) = (map, reference, issues);

    internal static MapItem Read(EdiMap map, Transaction transaction, Issues issues)
    {
        var reader = new MapReader(map, transaction.Reference, issues);
        reader._frames.Add(new Frame(map.Root));
        var last = transaction.Header;
        foreach (var segment in transaction.Segments) reader.Add(last = segment);
        var root = reader._frames[0];
        reader.CloseAbove(-1, transaction.Trailer ?? last);
        return root.Item;
    }

    private void Add(Segment segment)
    {
        // First in the order of the map, from the inner loop outwards. Then in any order, because partners swap segments.
        for (int depth = _frames.Count - 1; depth >= 0; depth--)
            if (Take(depth, _frames[depth].Position, _frames[depth].Level.Entries.Count)) return;
        for (int depth = _frames.Count - 1; depth >= 0; depth--)
            if (Take(depth, 0, _frames[depth].Position)) return;
        // N1 with an unknown qualifier starts a loop that the map does not have. The next segments belong to it, and not to the N1 loop before it.
        // Loops with the same identifier inside each other, such as HL, end together.
        int ended = _frames.FindLastIndex(one => Starts(one, segment.Id));
        while (ended > 1 && Starts(_frames[ended - 1], segment.Id)) ended--;
        if (ended > 0 && ended < _ended.Depth) _ended = (ended, segment.Id);
        if (!_map.IgnoreUnmapped)
            _issues.Add(segment.Number, segment.Id, 0, _reference, "The map has no entry for this segment here. Add it, or set ignoreUnmapped in the map.");

        static bool Starts(Frame frame, string id) => frame.Level.Entries[0].Id == id;

        bool Take(int depth, int from, int to)
        {
            var frame = _frames[depth];
            for (int at = from; at < to; at++)
            {
                var entry = frame.Level.Entries[at];
                if (entry.Loop is null && frame.Used[at] || !entry.Matches(segment)) continue;
                // An ended loop takes only the start of another inner loop with the same identifier.
                if (depth >= _ended.Depth && (entry.Loop is null || segment.Id != _ended.Id)) continue;
                CloseAbove(depth, segment);
                _ended = (int.MaxValue, "");
                (frame.Position, frame.Used[at]) = (at, true);
                bool starts = entry.Loop is not null;
                if (entry.Loop is { } loop)
                {
                    _frames.Add(new Frame(loop));
                    frame.Item.Loops[entry.LoopIndex].Add(_frames[^1].Item);
                    (frame, entry) = (_frames[^1], loop.Entries[0]);
                    frame.Used[0] = true;
                }
                Apply(segment, entry, frame.Item, written: entry.Fixed.Length > 0 && (starts || entry.Required));
                return true;
            }
            return false;
        }
    }

    /// <summary>Copies the fields. A required segment or the start of a loop with fixed values is written without a value too.</summary>
    private void Apply(Segment segment, MapEntry entry, MapItem item, bool written)
    {
        foreach (var (path, field) in entry.Fields)
            if (segment[path.Element].Get(path.Component, path.Repetition) is { Length: > 0 } value) (item.Fields[field], written) = (value, true);
        if (_map.IgnoreUnmapped) return;
        if (!written)
            _issues.Add(segment.Number, segment.Id, 0, _reference,
                "The data has no trace of this segment, because no field of the map has a value here. Set required and a fixed value if the segment always occurs, or set ignoreUnmapped in the map.");
        for (int element = 1; element <= segment.Elements.Count; element++)
        {
            var repetitions = segment[element].Repetitions;
            for (int repetition = 1; repetition <= repetitions.Count; repetition++)
                for (int component = 1; component <= repetitions[repetition - 1].Length; component++)
                {
                    var path = new ElementPath(element, repetition, component);
                    if (repetitions[repetition - 1][component - 1].Length > 0 && !entry.Fields.Any(one => one.Path == path) && !entry.Fixed.Any(one => one.Path == path))
                        _issues.Add(segment.Number, segment.Id, element, _reference,
                            $"The map has no field for {(repetitions.Count > 1 ? $"repetition {repetition}, " : "")}{(repetitions[repetition - 1].Length > 1 ? $"component {component} of " : "")}this element. Add it, or set ignoreUnmapped in the map.");
                }
        }
    }

    /// <summary>Ends the inner loops. The given segment is the first one after them.</summary>
    private void CloseAbove(int depth, Segment next)
    {
        for (int at = _frames.Count - 1; at > depth; at--)
        {
            var frame = _frames[at];
            for (int one = 0; one < frame.Used.Length; one++)
                if (frame.Level.Entries[one] is { Required: true } entry && !frame.Used[one])
                    _issues.Add(next.Number, next.Id, 0, _reference,
                        $"The map requires {(entry.Loop is { } loop ? $"the loop {loop.Name}" : $"the segment {entry.Id}")} in {frame.Level.Name} before this segment.");
            _frames.RemoveAt(at);
        }
    }
}

/// <summary>Writes the segments of a transaction in the order of a map.</summary>
internal static class MapWriter
{
    internal static List<Segment> Write(EdiMap map, MapItem item)
    {
        var segments = new List<Segment>();
        Write(map.Root, item, map.Root.Name, segments, inLoop: false);
        return segments;
    }

    private static void Write(MapLevel level, MapItem item, string path, List<Segment> segments, bool inLoop)
    {
        for (int at = 0; at < level.Entries.Count; at++)
        {
            var entry = level.Entries[at];
            if (entry.Loop is { } loop)
            {
                var items = item.Loops[entry.LoopIndex];
                if (entry.Required && items.Count == 0) throw new InvalidDataException($"{path} needs at least one {loop.Name}.");
                for (int one = 0; one < items.Count; one++) Write(loop, items[one], $"{path}.{loop.Name}[{one}]", segments, inLoop: true);
                continue;
            }
            bool starts = inLoop && at == 0;
            var values = entry.Fields.Where(one => !string.IsNullOrEmpty(item.Fields[one.Field])).Select(one => (one.Path, item.Fields[one.Field]!)).ToArray();
            if (values.Length == 0 && !entry.Required && !starts) continue;
            if (values.Length + entry.Fixed.Length == 0)
                throw new InvalidDataException($"{path} has no value for the segment {entry.Id}. Set one of: {string.Join(", ", entry.Fields.Select(one => level.Fields[one.Field]))}.");
            segments.Add(Build(entry.Id, entry.Fixed.Concat(values)));
        }
    }

    private static Segment Build(string id, IEnumerable<(ElementPath Path, string Value)> values)
    {
        // Sorted, so that empty places are filled up to the last value and nothing follows it.
        var elements = new List<Element>();
        foreach (var element in values.OrderBy(one => one.Path.Element).GroupBy(one => one.Path.Element))
        {
            while (elements.Count < element.Key - 1) elements.Add(new Element(""));
            var repetitions = new string[element.Max(one => one.Path.Repetition)][];
            for (int one = 0; one < repetitions.Length; one++)
            {
                var parts = element.Where(part => part.Path.Repetition == one + 1).ToArray();
                repetitions[one] = Enumerable.Repeat("", parts.Length == 0 ? 1 : parts.Max(part => part.Path.Component)).ToArray();
                foreach (var part in parts) repetitions[one][part.Path.Component - 1] = part.Value;
            }
            elements.Add(new Element(repetitions));
        }
        return new Segment(0, id, elements);
    }
}
