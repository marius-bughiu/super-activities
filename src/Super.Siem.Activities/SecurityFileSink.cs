using System.Text;
using Super.Extensions;

namespace Super.Siem.Activities;

// Append a run's records to private files of its own. Retention runs only when a file is
// opened, so a busy run cannot push its earlier records out.
internal sealed class SecurityFileSink(string directory, int maxFiles, int days, int rollBytes = 4 * 1024 * 1024)
    : ISink, IDisposable
{
    private static SinkOptions Options(TimeSpan flush) => new() { DiagnosticName = "SecurityFile", BatchSize = 256, DrainTimeout = flush };
    private FileStream? _file;
    private string? _path;
    private DateTime _opened;
    private long _complete;

    internal static Func<SinkPipeline> Create(string directory, int maxFiles, int days, TimeSpan flush)
    {
        PrivateFiles.Local(directory);
        return () => new SinkPipeline(new SecurityFileSink(directory, maxFiles, days), Options(flush));
    }

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lines = new StringBuilder();
        foreach (var item in batch) lines.Append(item.Properties["Record"]).Append('\n');
        byte[] bytes = Encoding.UTF8.GetBytes(lines.ToString());

        // A collector may move or delete a file while the run is still going. Start another one.
        if (_file != null && (_complete >= rollBytes || DateTime.UtcNow - _opened > TimeSpan.FromDays(1) ||
            !File.Exists(_path))) Dispose();
        if (_file == null)
        {
            _opened = DateTime.UtcNow;
            (_file, _path) = PrivateFiles.Security.Open(directory, maxFiles, days, _opened);
            _complete = 0;
        }
        Trim(_file);
        _file.Write(bytes);
        _file.Flush(flushToDisk: true);
        _complete += bytes.Length;
        return ValueTask.CompletedTask;
    }

    // A failed write can leave part of a line behind. Start again after the last complete
    // batch, or at the end of a file that a collector has truncated.
    private void Trim(FileStream file)
    {
        _complete = Math.Min(_complete, file.Length);
        file.SetLength(_complete);
        file.Position = _complete;
    }

    public void Dispose()
    {
        if (_file is not { } file) return;
        _file = null;
        using (file) Trim(file);
    }
}
