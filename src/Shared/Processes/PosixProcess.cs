using System.Runtime.InteropServices;

namespace Super.Shared;

/// <summary>What .NET 6 does not offer on Linux and macOS.</summary>
internal static class PosixProcess
{
    private const int Terminate = 15, Kill = 9, ExecuteAccess = 1;

    // Starts a program in a new session and replaces itself with it, so the ID stays the same. It is part of
    // util-linux, which every common distribution has, but not of macOS.
    private static readonly string? SetSid = OperatingSystem.IsLinux()
        ? new[] { "/usr/bin/setsid", "/bin/setsid" }.FirstOrDefault(File.Exists) : null;

    /// <summary>The launcher that gives a child its own process group, or null where none exists.</summary>
    internal static string? GroupLauncher => SetSid;

    internal static bool IsExecutable(string file) => access(file, ExecuteAccess) == 0;

    /// <summary>Asks the process, or its whole group, to end.</summary>
    internal static void Stop(int id, bool group) => _ = kill(group ? -id : id, Terminate);

    /// <summary>Ends every process of the group, also one whose parent is gone.</summary>
    internal static void KillGroup(int id) => _ = kill(-id, Kill);

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    [DllImport("libc", SetLastError = true)]
    private static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
}
