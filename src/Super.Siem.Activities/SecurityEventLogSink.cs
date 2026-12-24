using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Super.Extensions;

namespace Super.Siem.Activities;

// Write to the classic log that tools/Register-SuperEventLog.ps1 creates. System.Diagnostics.EventLog
// is no alternative: it registers a missing source by itself when a job runs as an administrator.
internal sealed class SecurityEventLogSink : ISink
{
    internal const string Log = "SuperActivities";
    internal const string Source = "M.Super.Siem";
    // A failed batch is sent again as a whole. One event per batch keeps the others from being repeated.
    private static SinkOptions Options(TimeSpan flush) => new() { DiagnosticName = "SecurityEventLog", BatchSize = 1, DrainTimeout = flush };

    /// <summary>A factory for one run's pipeline, or null if this machine has no registered log.</summary>
    internal static Func<SinkPipeline>? Create(TimeSpan flush) =>
        IsRegistered() ? () => new SinkPipeline(new SecurityEventLogSink(), Options(flush)) : null;

    private static bool IsRegistered() => Registration(@"\" + Source, static _ => true);

    /// <summary>
    /// Whether the log keeps its old events and has no archive. As soon as it is full, Windows accepts every
    /// further event, reports success and drops it. A job may not read the log, so it cannot find that out.
    /// </summary>
    internal static bool DropsEventsWhenFull() =>
        Registration("", static log => log.GetValue("Retention") is int and not 0 && log.GetValue("AutoBackupLogFiles") is not 1);

    private static bool Registration(string path, Predicate<RegistryKey> check)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\EventLog\{Log}{path}");
            return key != null && check(key);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Windows accepts an unknown source and writes its events to the Application log. An administrator
        // can remove the registration while a job runs, so check it for each event.
        if (!IsRegistered()) throw new InvalidOperationException("The event log is not registered.");
        foreach (var item in batch) Write(SecurityLogEntry.From(item));
        return ValueTask.CompletedTask;
    }

    private static void Write(SecurityLogEntry entry)
    {
        const ushort error = 1, information = 4;
        // Open the source each time. A handle would not survive a restart of the service or a new registration.
        using var source = RegisterEventSourceW(null, Source);
        if (source.IsInvalid || !ReportEventW(source, entry.IsError ? error : information, 0, (uint)entry.Id,
            IntPtr.Zero, 2, 0, [entry.Message, entry.Record], IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private sealed class SourceHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => DeregisterEventSource(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SourceHandle RegisterEventSourceW(string? server, string source);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReportEventW(SourceHandle source, ushort type, ushort category, uint id, IntPtr user,
        ushort count, uint size, string[] strings, IntPtr data);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeregisterEventSource(IntPtr source);
}
