using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Shared;

namespace Super.Cli.Trail;

/// <summary>One line of an audit file and where it was found.</summary>
internal sealed record ChainLine(string File, int Number, byte[] Bytes, JsonObject? Fields, string? Problem)
{
    private string? _digest;
    /// <summary>Position in the file after the line and its line break.</summary>
    internal long End { get; init; }
    internal string Digest => _digest ??= AuditChain.Digest(Bytes);
    internal CheckpointSignature? Signature { get; init; }
    internal bool HasChainFields => (Id(AuditChain.Id) ?? (object?)Long(AuditChain.Sequence) ?? Text(AuditChain.Previous)) != null;
    internal string? Text(string name) => Fields?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    internal Guid? Id(string name) => Guid.TryParseExact(Text(name), "D", out var id) ? id : null;
    internal long? Long(string name) => Fields?[name] is JsonValue value && value.TryGetValue(out long number) ? number : null;
}

/// <summary>The part of a file that holds one segment, and the number of its first line.</summary>
internal readonly record struct ChainPlace(string File, long Start, long End, int Number);

/// <summary>A run of records that ends with its signature. The signature line has no chain ID of its own.</summary>
internal sealed record ChainSegment(ChainPlace Place, List<ChainLine> Records, ChainLine? Signature)
{
    private string? _key;
    private HashSet<string>? _named;
    internal ChainLine First => Records[0];
    internal ChainLine Last => Records[^1];

    /// <summary>The same for two segments with the same records.</summary>
    internal string Key => _key ??= AuditChain.Digest(Encoding.ASCII.GetBytes(string.Concat(Records.Select(line => line.Digest))));

    /// <summary>The digests that its records and its signature repeat, each for the line before it.</summary>
    internal HashSet<string> Named => _named ??= [.. Records.Select(line => line.Text(AuditChain.Previous))
        .Append(Signature?.Signature!.CheckpointSha256).OfType<string>()];
}

internal static class ChainFiles
{
    // The robot closes a segment at about 1 MiB. A whole append blob of one chain can be much larger.
    internal const long MaxFile = 4L * 1024 * 1024 * 1024;
    private const int MaxLine = 1024 * 1024;
    // A segment has to fit into memory. The robot never writes one above 4 MiB. A file without signatures can be longer.
    private const int MaxSegment = 16 * 1024 * 1024;

    internal static IEnumerable<string> Find(string path) => File.Exists(path) ? [path] : Directory.Exists(path)
        ? DiskPaths.Files(path, "*.jsonl", below: true).Order(StringComparer.Ordinal)
        : throw new FileNotFoundException(null, path);

    /// <summary>The attached files below the folder, or next to a single file.</summary>
    internal static IEnumerable<string> Attached(string path) => (File.Exists(path)
        ? DiskPaths.Files(Path.GetDirectoryName(Path.GetFullPath(path))!, "super-evidence-*.bin", below: false)
        : DiskPaths.Files(path, "super-evidence-*.bin", below: true)).Order(StringComparer.Ordinal);

    /// <summary>Split a file after each signature. Lines without one form an unsigned segment, or several if they are many.</summary>
    internal static IEnumerable<ChainSegment> Read(string path, CancellationToken token) => Read(new ChainPlace(path, 0, long.MaxValue, 1), token);

    /// <summary>Read one segment again.</summary>
    internal static ChainSegment Load(ChainPlace place, string key, CancellationToken token) =>
        Read(place, token).ToArray() is [var segment] && segment.Key == key ? segment
            : throw new InvalidDataException($"{place.File} changed during the check. Run it again.");

    private static IEnumerable<ChainSegment> Read(ChainPlace place, CancellationToken token)
    {
        var (records, start, number) = (new List<ChainLine>(), place.Start, place.Number);
        ChainSegment Segment(ChainLine last, ChainLine? signature)
        {
            var segment = new ChainSegment(new(place.File, start, last.End, number), records, signature);
            (records, start, number) = ([], last.End, last.Number + 1);
            return segment;
        }
        foreach (var line in Lines(place))
        {
            token.ThrowIfCancellationRequested();
            if (line.Signature == null)
            {
                if (records.Count > 0 && records[^1].End - start >= MaxSegment) yield return Segment(records[^1], null);
                records.Add(line);
            }
            else yield return Segment(line, line);
        }
        if (records.Count > 0) yield return Segment(records[^1], null);
    }

    private static IEnumerable<ChainLine> Lines(ChainPlace place)
    {
        string path = place.File;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxFile) throw new InvalidDataException($"{path} is larger than 4 GiB.");
        stream.Position = place.Start;
        using var input = new BufferedStream(stream, 64 * 1024);
        var line = new MemoryStream();
        long at = place.Start;
        for (int number = place.Number, value; ;)
        {
            value = at < place.End ? input.ReadByte() : -1;
            if (value != -1) at++;
            if (value is not (-1 or '\n'))
            {
                if (line.Length == MaxLine) throw new InvalidDataException($"{path}:{number} is longer than 1 MiB.");
                line.WriteByte((byte)value);
                continue;
            }
            if (line.Length > 0 && !(value == -1 && IsMark(line.ToArray()))) yield return Parse(path, number, line.ToArray(), complete: value != -1) with { End = at };
            if (value == -1) yield break;
            line.SetLength(0);
            number++;
        }
    }

    // A segment on the robot can end with marks of the destinations that already have it.
    private static bool IsMark(byte[] end) => end[0] == '#' && end.All(static b => b == '#' || char.IsAsciiHexDigitLower((char)b));

    private static ChainLine Parse(string path, int number, byte[] bytes, bool complete)
    {
        if (!complete) return new(path, number, bytes, null, "the line is cut off");
        try
        {
            // The digest covers the bytes. Other bytes for the same values would hide an edit from a JSON tool.
            if (!CanonicalJson.From(bytes).AsSpan().SequenceEqual(bytes)) return new(path, number, bytes, null, "the line is not canonical JSON");
            var fields = JsonNode.Parse(bytes) as JsonObject ?? throw new FormatException();
            return new(path, number, bytes, fields, null) { Signature = CheckpointSignature.Read(fields) };
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return new(path, number, bytes, null, "the line is not an audit record"); }
    }
}
