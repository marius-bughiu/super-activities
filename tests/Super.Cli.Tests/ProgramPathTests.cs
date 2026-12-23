using System.ComponentModel;
using System.Diagnostics;
using Xunit;

namespace Super.Cli.Tests;

public sealed class ProgramPathTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super CLI programs ");

    [Fact]
    public void OnlyFoldersOfThePathAreSearched()
    {
        string first = Program(_root.CreateSubdirectory("first"), "tool"), second = Program(_root.CreateSubdirectory("second"), "tool");
        string empty = _root.CreateSubdirectory("empty").FullName;
        string relative = $"programs-{Guid.NewGuid():N}";
        Program(Directory.CreateDirectory(relative), "tool");
        try
        {
            Assert.Equal(first, Find("", ".", relative, Path.Combine(empty, "missing"), empty, Path.GetDirectoryName(first)!, Path.GetDirectoryName(second)!));
            foreach (string? path in new[] { null, "", ".", relative, empty })
                Assert.Throws<Win32Exception>(() => ProgramPath.Find("tool", path));
        }
        finally { Directory.Delete(relative, recursive: true); }

        string Find(params string[] folders) => ProgramPath.Find("tool", string.Join(Path.PathSeparator, folders));
    }

    [Theory]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)] // Everybody but the owner can run it.
    public void AFileThatThisUserCannotRunIsSkipped(UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess && (mode & UnixFileMode.OtherExecute) != 0) return;
        string first = Program(_root.CreateSubdirectory("first ü"), "tool"), second = Program(_root.CreateSubdirectory("second ü"), "tool");
        string path = $"{Path.GetDirectoryName(first)}:{Path.GetDirectoryName(second)}";
        Assert.Equal(first, ProgramPath.Find("tool", path));
        File.SetUnixFileMode(first, mode);
        Assert.Equal(second, ProgramPath.Find("tool", path));
    }

    [Fact]
    public async Task AProgramInTheCurrentFolderIsNotStarted()
    {
        // The current folder is a project from somebody else and contains a program with the name of Git.
        var project = _root.CreateSubdirectory("project");
        Program(project, "git");
        string list = Path.Combine(_root.FullName, "repos.txt");
        await File.WriteAllTextAsync(list, "repository");
        var repository = _root.CreateSubdirectory("repository");
        await RunAsync(ProgramPath.Find("git"), repository.FullName, "init", "--template=", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(repository.FullName, "project.json"), """{"designOptions":{"outputType":"Library"}}""");

        var (code, output) = await RunAsync(ProgramPath.Find("dotnet"), project.FullName,
            typeof(Super.Cli.Program).Assembly.Location, "verify", "--repos", list);
        Assert.True(code == 0, output);
        Assert.Contains("Skipped Library project", output);
    }

    // Ends with an error for every argument that this test passes to Git.
    private static string Program(DirectoryInfo folder, string name)
    {
        string file = Path.Combine(folder.FullName, name);
        if (OperatingSystem.IsWindows())
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), file += ".exe");
            return file;
        }
        File.WriteAllText(file, "#!/bin/sh\necho planted program >&2\nexit 1\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return file;
    }

    private static async Task<(int Code, string Output)> RunAsync(string program, string folder, params string[] args)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(guard.Token);
            var error = process.StandardError.ReadToEndAsync(guard.Token);
            await process.WaitForExitAsync(guard.Token);
            return (process.ExitCode, await output + await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    public void Dispose()
    {
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }
}
