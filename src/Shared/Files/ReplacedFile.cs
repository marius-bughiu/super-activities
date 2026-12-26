namespace Super.Shared;

/// <summary>Writes a temporary file in the same folder and moves it into place after the last byte.</summary>
internal static class ReplacedFile
{
    /// <summary>Returns the result of the write. If it fails or is canceled, the previous file stays and the temporary one is deleted.
    /// Without <paramref name="overwrite"/>, an existing file is an IOException.</summary>
    internal static T Write<T>(string path, string prefix, Func<FileStream, T> write, CancellationToken cancellation = default, bool overwrite = true)
    {
        var target = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{prefix}-{Guid.NewGuid():N}.tmp");
        try
        {
            T result;
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0))
            {
                result = write(file);
                file.Flush(flushToDisk: true);
            }
            // The last moment at which the previous file can still stay.
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite);
            return result;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
