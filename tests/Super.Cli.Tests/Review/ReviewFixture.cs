using System.Diagnostics;
using System.Text.Json;
using Super.Cli.Review;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Review;

/// <summary>A temporary folder, and both commands without a process.</summary>
public sealed class ReviewFixture : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super CLI review ");

    internal string Root => _root.FullName;
    internal static string Sample(string version) => Path.Combine(AppContext.BaseDirectory, "workflow-review", version);

    internal string Write(string path, string content)
    {
        string full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    internal static Task<string> DiffAsync(int exit, params string[] args) => RunAsync(DiffCommand.RunAsync, exit, ["diff", .. args]);
    internal static Task<string> DigestAsync(int exit, params string[] args) => RunAsync(DigestCommand.RunAsync, exit, ["digest", .. args]);

    /// <summary>Runs the program itself, for a test that needs another current folder.</summary>
    internal static async Task<(int Exit, string Text)> ProcessAsync(string folder, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", [Path.Combine(AppContext.BaseDirectory, "Super.Cli.dll"), .. args])
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var tool = Process.Start(start)!;
        var error = tool.StandardError.ReadToEndAsync();
        string output = await tool.StandardOutput.ReadToEndAsync();
        await tool.WaitForExitAsync();
        return (tool.ExitCode, output + await error);
    }

    /// <summary>The JSON report. Every report that a test creates must match the published schema.</summary>
    internal static async Task<JsonElement> JsonAsync(int exit, params string[] args)
    {
        string json = await DiffAsync(exit, [.. args, "--format", "json"]);
        Assert.Empty(JsonSchemaValidator.Validate(json, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "diff.schema.json"))));
        return JsonDocument.Parse(json).RootElement;
    }

    internal static Task<string> ProvenanceAsync(int exit, params string[] args) => RunAsync(Super.Cli.Provenance.ProvenanceCommand.RunAsync, exit, ["provenance", "check", .. args]);

    private static async Task<string> RunAsync(Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> command, int exit, string[] args)
    {
        // As on Windows. A report has the same bytes everywhere, or it would exceed its limit there.
        using var output = new StringWriter { NewLine = "\r\n" };
        using var error = new StringWriter { NewLine = "\n" };
        int code = await command(args, output, error, CancellationToken.None);
        Assert.True(code == exit, $"Exit code {code}: {error}{output}");
        Assert.True(code == 2 ? output.ToString().Length == 0 : error.ToString().Length == 0, error.ToString());
        return code == 2 ? error.ToString() : output.ToString();
    }

    internal string Git(params string[] args) => GitIn(Root, args);

    /// <summary>Commits everything in the folder and returns the ID.</summary>
    internal string Commit(string message)
    {
        Git("add", "--all");
        Git("commit", "--allow-empty", "--quiet", "--message", message);
        return Git("rev-parse", "HEAD");
    }

    // Without maintenance: Git can start it in the background after a commit and move the objects of a test to another file.
    internal static string GitIn(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git", ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false",
            "-c", "maintenance.auto=false", "-c", "gc.auto=0", .. args])
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(folder, "no-global-config");
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        foreach (string key in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR" }) start.Environment.Remove(key);
        using var git = Process.Start(start)!;
        var errors = git.StandardError.ReadToEndAsync();
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, errors.Result);
        return output.Trim();
    }

    public void Dispose()
    {
        // Git writes its objects as read-only files, which Windows refuses to delete.
        foreach (var file in _root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })) file.Attributes = FileAttributes.Normal;
        _root.Delete(recursive: true);
    }
}
