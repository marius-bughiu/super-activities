using System.Diagnostics;
using Xunit;

namespace ReleaseTools.Tests;

public sealed class PinTests : IDisposable
{
    private const string Prefix = "M.Super.Extensions-v";
    private readonly DirectoryInfo _repo = Directory.CreateTempSubdirectory("release pins ");

    [Fact]
    public void StableReleaseAndDryRunUseOnlyStableTagsReachableFromHead()
    {
        CommitFirstVersion();
        Git("tag", Prefix + "1.0.1");
        Git("commit", "--allow-empty", "-m", "next release");
        Git("tag", Prefix + "1.1.0-rc.1");
        Git("tag", "-a", Prefix + "1.1.0", "-m", "stable");
        Assert.Equal("1.1.0", Select());

        Git("tag", Prefix + "1.2.0-alpha.1");
        Assert.Equal("1.1.0", Select());
        Assert.Equal("1.1.0", Select(""));
        Assert.Equal("1.2.0-alpha.1", Select("2.0.0-rc.1"));

        Git("checkout", "--detach", "HEAD~1");
        Assert.Equal("1.0.1", Select());
        Assert.Equal("1.0.1", Select("2.0.0-rc.1"));
    }

    [Fact]
    public void PrereleaseUsesNumericOrderingAndPrefersMatchingStableRelease()
    {
        CommitFirstVersion();
        Git("tag", Prefix + "1.9.9");
        Git("tag", Prefix + "1.10.0-rc.2");
        Git("tag", Prefix + "1.10.0-rc.10");
        Assert.Equal("1.10.0-rc.10", Select("2.0.0-beta"));
        Git("tag", Prefix + "1.10.0");
        Assert.Equal("1.10.0", Select("2.0.0-beta"));
    }

    [Fact]
    public void SkipsMalformedAndUnrelatedTagsAndRequiresStableForStableRelease()
    {
        CommitFirstVersion();
        Git("tag", Prefix + "1.0.0-rc.1");
        foreach (var invalid in new[] { "9.0", "09.0.0", "9.0.0.1", "9.0.0+build", "9.0.0-rc.01" })
            Git("tag", Prefix + invalid);
        Git("tag", "M.Super.Other-v9.0.0");

        var error = Assert.Throws<InvalidOperationException>(() => Select());
        Assert.Contains("Release M.Super.Extensions first", error.Message);
        Assert.Equal("1.0.0-rc.1", Select("2.0.0-alpha"));
        Assert.Equal("9.0.0", DependencyPin.Select(_repo.FullName, "M.Super.Other-v", "2.0.0"));
    }

    [Fact]
    public void RejectsMalformedReleaseVersions()
    {
        CommitFirstVersion();
        Git("tag", Prefix + "1.0.0");
        Assert.Throws<ArgumentException>(() => Select("2.0.0-rc.01"));
        Assert.Throws<ArgumentException>(() => Select("not-a-version"));
    }

    [Fact]
    public void GitErrorsAreNotReportedAsMissingTags()
    {
        Git("init", "--template=");
        var error = Assert.Throws<InvalidOperationException>(() => Select());
        Assert.DoesNotContain("Release M.Super.Extensions first", error.Message);
    }

    private string Select(string version = "2.0.0") => DependencyPin.Select(_repo.FullName, Prefix, version);

    private void CommitFirstVersion()
    {
        Git("init", "--template=");
        Git("commit", "--allow-empty", "-m", "first release");
    }

    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _repo.FullName,
            ArgumentList = { "-c", "user.name=Release Tests", "-c", "user.email=tests@example.invalid" },
            RedirectStandardError = true
        };
        // Keep the fixture independent of hooks, signing settings and any inherited Git directory.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_repo.FullName, "empty.gitconfig");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        var error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, error);
    }

    public void Dispose()
    {
        // Git marks loose objects read-only on Windows.
        if (OperatingSystem.IsWindows())
            foreach (var file in _repo.EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
        _repo.Delete(recursive: true);
    }
}
