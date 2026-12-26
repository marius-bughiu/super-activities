namespace Super.Cli;

internal static class ReportFile
{
    // ownerOnly: Only this user can read the file. On Windows the folder decides that.
    internal static async Task SaveAsync(string path, byte[] contents, CancellationToken token, bool ownerOnly = false)
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".super-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
            if (ownerOnly && !OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temporary, options)) await stream.WriteAsync(contents, token);
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
}
