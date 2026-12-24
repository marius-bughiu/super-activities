using System.Runtime.InteropServices;
using System.Text;
using Super.Extensions;

namespace Super.Siem.Activities;

// Write each record as one line to the standard output of the executor, for a container's log collector.
// Several executors can share that pipe. Linux keeps a write whole only up to 4,096 bytes.
internal sealed class SecurityOutputSink(int descriptor = 1, int limit = 4096) : ISink
{
    // A failed batch is sent again as a whole. One line per batch keeps the others from being repeated.
    private static SinkOptions Options(TimeSpan flush) => new() { DiagnosticName = "SecurityOutput", BatchSize = 1, DrainTimeout = flush };
    private bool _torn;

    /// <summary>A factory for one run's pipeline, or null on Windows.</summary>
    internal static Func<SinkPipeline>? Create(TimeSpan flush) =>
        OperatingSystem.IsWindows() ? null : () => new SinkPipeline(new SecurityOutputSink(), Options(flush));

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var item in batch)
        {
            string line = SecurityLogEntry.Fit(item.Properties["Record"], limit - 1) + "\n";
            Write(Encoding.UTF8.GetBytes(_torn ? "\n" + line : line));
        }
        return ValueTask.CompletedTask;
    }

    // A workflow can redirect Console.Out, and the stream behind it hides that a pipe was closed.
    private void Write(ReadOnlySpan<byte> line)
    {
        const int interrupted = 4; // EINTR
        while (!line.IsEmpty)
        {
            nint written = write(descriptor, ref MemoryMarshal.GetReference(line), line.Length);
            if (written > 0)
            {
                line = line[(int)written..];
                // If the rest fails, end this line before the next attempt.
                _torn = !line.IsEmpty;
            }
            else if (Marshal.GetLastPInvokeError() != interrupted) throw new IOException("Could not write to standard output.");
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int descriptor, ref byte data, nint count);
}
