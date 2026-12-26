using Microsoft.Win32.SafeHandles;

namespace Super.Data.Activities;

/// <summary>
/// A file that is read at given positions. It is closed between two batches, so that the activities in a scope can
/// move other files and a suspended or aborted job keeps nothing open.
/// </summary>
internal sealed class SourceFile : IDisposable
{
    private readonly string _path;
    private readonly DateTime _written;
    private SafeFileHandle? _handle;

    internal SourceFile(string path, CancellationToken cancellation)
    {
        (_path, Cancellation) = (path, cancellation);
        Open();
        Length = RandomAccess.GetLength(_handle!);
        _written = File.GetLastWriteTimeUtc(path);
    }

    internal long Length { get; }

    /// <summary>Stops the next read. Every page and block is read here, so a row that needs many of them stops too.</summary>
    internal CancellationToken Cancellation { get; set; }

    /// <summary>Opens the file again. A changed file cannot be continued.</summary>
    internal void Reopen()
    {
        if (_handle is not null) return;
        Open();
        if (RandomAccess.GetLength(_handle!) != Length || File.GetLastWriteTimeUtc(_path) != _written)
        {
            Dispose();
            throw new IOException("The file changed while it was read.");
        }
    }

    internal void Read(long position, Span<byte> buffer)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (position < 0 || position + buffer.Length > Length) throw new InvalidDataException("ends too early or points outside its data");
        while (buffer.Length > 0)
        {
            int count = RandomAccess.Read(_handle ?? throw new ObjectDisposedException(nameof(SourceFile)), buffer, position);
            if (count == 0) throw new InvalidDataException("ends too early");
            position += count;
            buffer = buffer[count..];
        }
    }

    private void Open() => _handle = File.OpenHandle(_path, options: FileOptions.RandomAccess);

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
    }
}
