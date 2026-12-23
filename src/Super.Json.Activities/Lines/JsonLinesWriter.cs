using System.Collections;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// Writes one record at a time. A failed write leaves the previous content of the file.
internal static class JsonLinesWriter
{
    /// <summary>Replaces the file after all records were written to a temporary file next to it.</summary>
    internal static long Replace(string path, IEnumerable records)
    {
        var target = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".super-json-{Guid.NewGuid():N}.tmp");
        try
        {
            long count;
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0))
                count = Write(file, records);
            File.Move(temporary, target, overwrite: true);
            return count;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>Adds records to the end and cuts the file back to its previous length if one fails.</summary>
    internal static long Append(string path, IEnumerable records)
    {
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
        return Append(file, records);
    }

    // The file must have no buffer. SetLength would write it first and fail again on a full disk.
    internal static long Append(FileStream file, IEnumerable records)
    {
        var length = file.Length;
        try
        {
            if (length > 0)
            {
                file.Position = length - 1;
                // Do not continue an unfinished last line.
                if (file.ReadByte() != '\n') file.WriteByte((byte)'\n');
            }
            return Write(file, records);
        }
        catch
        {
            file.SetLength(length);
            throw;
        }
    }

    private static long Write(FileStream file, IEnumerable records)
    {
        // Not disposed, because that would write the rest after an error.
        var buffer = new BufferedStream(file, 64 * 1024);
        long count = 0;
        foreach (var record in records)
        {
            var name = $"Item {count + 1}";
            byte[] line;
            try { line = JsonLinesReader.Utf8.GetBytes(JsonText.FromToken(JsonInput.Read(record, name)) + "\n"); }
            catch (EncoderFallbackException) { throw new ArgumentException($"{name} contains text that is not valid Unicode.", name); }
            // The line break does not count, as in the reader.
            if (line.Length - 1 > JsonLinesReader.MaxBytes) throw new ArgumentException($"{name} is longer than {JsonLinesReader.MaxBytes} bytes.", name);
            buffer.Write(line);
            count++;
        }
        buffer.Flush();
        file.Flush(flushToDisk: true);
        return count;
    }
}
