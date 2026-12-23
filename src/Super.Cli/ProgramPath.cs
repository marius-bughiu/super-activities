using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Super.Cli;

/// <summary>
/// Finds another program on the PATH only. By name alone, Windows and .NET first look in the
/// current folder, which can be a project that somebody else wrote.
/// </summary>
internal static class ProgramPath
{
    internal static string Find(string name) => Find(name, Environment.GetEnvironmentVariable("PATH"));

    internal static string Find(string name, string? path)
    {
        string file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (string entry in (path ?? "").Split(Path.PathSeparator))
        {
            string folder = OperatingSystem.IsWindows() ? entry.Trim(' ', '"') : entry;
            // An empty or relative entry would mean the current folder again.
            if (!Path.IsPathFullyQualified(folder)) continue;
            string program = Path.Combine(folder, file);
            if (File.Exists(program) && (OperatingSystem.IsWindows() || Access(program, Execute) == 0)) return program;
        }
        // What a start by name throws. The commands explain it.
        throw new Win32Exception(2, $"Cannot find {name} in a folder of the PATH environment variable.");
    }

    // Asks whether this user can run the file. The mode alone does not say that, because it depends on the owner.
    [DllImport("libc", EntryPoint = "access")]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    private const int Execute = 1;
}
