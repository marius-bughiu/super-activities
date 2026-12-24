using System.Globalization;
using System.Text;

namespace Super.Cli.Guard;

/// <summary>Appends one line to the file of the day. Several agents can write to it at the same time.</summary>
internal static class AuditFile
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    /// <summary>A folder of this user, outside the project that the agent works in.</summary>
    internal static string DefaultFolder()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return root.Length > 0 ? Path.Combine(root, "Super", "agent-audit") : throw new IOException("This user has no local data folder.");
    }

    internal static string Append(string folder, DateTime time, string line)
    {
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, owner | UnixFileMode.UserExecute);

        string path = Path.Combine(folder, $"super-agent-{time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.jsonl");
        if (new FileInfo(path).LinkTarget != null) throw new IOException("The audit file is a link.");
        // The exclusive open is also the lock between processes.
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 0 };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = owner;
        long deadline = Environment.TickCount64 + (long)Wait.TotalMilliseconds;
        while (true)
        {
            try
            {
                using var stream = new FileStream(path, options);
                bool torn = false;
                if (stream.Length > 0)
                {
                    stream.Seek(-1, SeekOrigin.End);
                    torn = stream.ReadByte() != '\n';
                }
                // Start a new line after a write that a crash cut off.
                stream.Write(Encoding.UTF8.GetBytes((torn ? "\n" : "") + line + "\n"));
                return path;
            }
            catch (IOException ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException) && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(10);
            }
        }
    }
}
