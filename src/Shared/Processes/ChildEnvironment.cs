namespace Super.Shared;

/// <summary>
/// The environment of a child process. The executor's own variables can hold credentials, so a child gets only the
/// ones that programs need to start, and those that the caller names.
/// </summary>
internal static class ChildEnvironment
{
    private static readonly string[] Windows =
    [
        "SystemRoot", "windir", "SystemDrive", "ComSpec", "PATHEXT", "TEMP", "TMP", "USERPROFILE", "USERNAME", "HOMEDRIVE",
        "HOMEPATH", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432",
        "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "OS"
    ];
    private static readonly string[] Unix = ["HOME", "USER", "LOGNAME", "SHELL", "TMPDIR", "LANG", "LC_ALL", "LC_CTYPE", "TZ"];

    internal static Dictionary<string, string> Create(IEnumerable<KeyValuePair<string, string>> named, Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var result = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var name in OperatingSystem.IsWindows() ? Windows : Unix)
            if (read(name) is { Length: > 0 } value) result[name] = value;
        // A relative entry in PATH would let the child start programs from its current directory. cmd.exe looks there
        // first unless this variable exists.
        result["PATH"] = string.Join(Path.PathSeparator, ProgramPath.Folders(read("PATH")));
        if (OperatingSystem.IsWindows()) result["NoDefaultCurrentDirectoryInExePath"] = "1";
        foreach (var (name, value) in named)
        {
            if (string.IsNullOrEmpty(name) || name.Contains('=') || name.Contains('\0') || value is null || value.Contains('\0'))
                throw new ArgumentException("An environment variable needs a name without '=' and a value.");
            result[name] = value;
        }
        return result;
    }
}
