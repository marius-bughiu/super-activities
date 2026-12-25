using System.IO.Compression;
using Snappier;

namespace Super.Data.Activities;

/// <summary>Compression of managed code only. Every method writes at most the given limit.</summary>
internal static class Compression
{
    internal static byte[] Snappy(ReadOnlySpan<byte> data) => Snappier.Snappy.CompressToArray(data);

    internal static byte[] Zstandard(ReadOnlySpan<byte> data)
    {
        using var compressor = new ZstdSharp.Compressor(3);
        return compressor.Wrap(data).ToArray();
    }

    internal static byte[] Gzip(ReadOnlySpan<byte> data) => Write(data, output => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true));

    internal static byte[] Deflate(ReadOnlySpan<byte> data) => Write(data, output => new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true));

    private static byte[] Write(ReadOnlySpan<byte> data, Func<Stream, Stream> open)
    {
        using var output = new MemoryStream();
        using (var stream = open(output)) stream.Write(data);
        return output.ToArray();
    }

    /// <summary>Size that a Snappy block declares.</summary>
    internal static int SnappySize(ReadOnlySpan<byte> data, int limit) =>
        Limits.Check(Snappier.Snappy.GetUncompressedLength(data), limit, "a compressed block");

    internal static int Unsnappy(ReadOnlySpan<byte> data, Span<byte> output)
    {
        if (SnappySize(data, output.Length) != output.Length) throw Damaged();
        return Snappier.Snappy.Decompress(data, output);
    }

    internal static int Unzstandard(ReadOnlySpan<byte> data, Span<byte> output)
    {
        using var decompressor = new ZstdSharp.Decompressor();
        return decompressor.Unwrap(data, output);
    }

    /// <summary>Reads a stream that must end within the output.</summary>
    internal static int Read(Stream stream, Span<byte> output)
    {
        int total = 0;
        while (total < output.Length)
        {
            int count = stream.Read(output[total..]);
            if (count == 0) return total;
            total += count;
        }
        return stream.ReadByte() < 0 ? total : throw Damaged();
    }

    /// <summary>Reads a stream of unknown length up to a limit.</summary>
    internal static byte[] ReadAll(Stream stream, int limit)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        for (int count; (count = stream.Read(buffer)) > 0;)
        {
            Limits.Check(output.Length + count, limit, "a compressed block");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    /// <summary>Decompresses an LZ4 block without a frame.</summary>
    internal static int Unlz4(ReadOnlySpan<byte> data, Span<byte> output)
    {
        int read = 0, written = 0;
        while (read < data.Length)
        {
            int token = data[read++];
            int literals = Length(token >> 4, data, ref read);
            data.Slice(read, literals).CopyTo(output[written..]);
            (read, written) = (read + literals, written + literals);
            // The last sequence has no match.
            if (read == data.Length) return written;
            int offset = data[read] | data[read + 1] << 8;
            read += 2;
            int match = Length(token & 15, data, ref read) + 4;
            if (offset == 0 || offset > written || match > output.Length - written) throw Damaged();
            // The match may overlap its own output, so copy byte by byte.
            for (int end = written + match; written < end; written++) output[written] = output[written - offset];
        }
        return written;

        static int Length(int length, ReadOnlySpan<byte> data, ref int read)
        {
            if (length != 15) return length;
            byte next;
            do length = checked(length + (next = data[read++]));
            while (next == 255);
            return length;
        }
    }

    private static InvalidDataException Damaged() => new("has a damaged compressed block");
}
