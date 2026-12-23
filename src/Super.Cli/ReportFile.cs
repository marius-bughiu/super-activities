namespace Super.Cli;

internal static class ReportFile
{
    internal static async Task SaveAsync(string path, byte[] contents, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".super-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, contents, token);
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
}
