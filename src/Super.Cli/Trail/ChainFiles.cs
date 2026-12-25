using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Shared;

namespace Super.Cli.Trail;

/// <summary>One line of an audit file and where it was found.</summary>
internal sealed record ChainLine(string File, int Number, byte[] Bytes, JsonObject? Fields, string? Problem)
{
    private string? _digest;
    internal string Digest => _digest ??= AuditChain.Digest(Bytes);
    internal CheckpointSignature? Signature { get; init; }
    internal string? Text(string name) => Fields?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    internal Guid? Id(string name) => Guid.TryParseExact(Text(name), "D", out var id) ? id : null;
    internal long? Long(string name) => Fields?[name] is JsonValue value && value.TryGetValue(out long number) ? number : null;
}

/// <summary>A run of records that ends with its signature. The signature line has no chain ID of its own.</summary>
internal sealed record ChainSegment(List<ChainLine> Records, ChainLine? Signature)
{
    internal ChainLine First => Records[0];
    internal ChainLine Last => Records[^1];
}

internal static class ChainFiles
{
    // The robot closes a segment at about 1 MiB. A whole append blob of one chain can be much larger.
    private const long MaxFile = 4L * 1024 * 1024 * 1024;
    private const int MaxLine = 1024 * 1024;

    internal static IEnumerable<string> Find(string path) => File.Exists(path) ? [path] : Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*.jsonl", new EnumerationOptions
            // A folder without access must not look like one without chains.
            { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })
            .Order(StringComparer.Ordinal)
        : throw new FileNotFoundException(null, path);

    /// <summary>Split a file after each signature. Lines without a signature at the end form an unsigned segment.</summary>
    internal static IEnumerable<ChainSegment> Read(string path, CancellationToken token)
    {
        var records = new List<ChainLine>();
        foreach (var line in Lines(path))
        {
            token.ThrowIfCancellationRequested();
            if (line.Signature == null) records.Add(line);
            else
            {
                yield return new(records, line);
                records = [];
            }
        }
        if (records.Count > 0) yield return new(records, null);
    }

    private static IEnumerable<ChainLine> Lines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxFile) throw new InvalidDataException($"{path} is larger than 4 GiB.");
        using var input = new BufferedStream(stream, 64 * 1024);
        var line = new MemoryStream();
        for (int number = 1, value; ;)
        {
            value = input.ReadByte();
            if (value is not (-1 or '\n'))
            {
                if (line.Length == MaxLine) throw new InvalidDataException($"{path}:{number} is longer than 1 MiB.");
                line.WriteByte((byte)value);
                continue;
            }
            if (line.Length > 0) yield return Parse(path, number, line.ToArray(), complete: value != -1);
            if (value == -1) yield break;
            line.SetLength(0);
            number++;
        }
    }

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
