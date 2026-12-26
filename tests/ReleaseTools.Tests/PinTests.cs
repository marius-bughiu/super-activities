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

    [Theory]
    [InlineData("RunContext.cs", false)]
    [InlineData("PublicAPI.Shipped.txt", true)]
    [InlineData("PublicAPI.Unshipped.txt", true)]
    public void SourceCheckFailsOnlyForDependencyChangesSinceTheEligibleTag(string file, bool publicApi)
    {
        CommitFirstVersion();
        Git("tag", "-a", Prefix + "1.0.1", "-m", "stable");
        CommitFile("Super.Extensions.Abstractions", file);
        Assert.Equal("1.0.1", CheckedPin());

        CommitFile("Super.Extensions", file);
        Git("branch", Prefix + "1.0.1"); // A same-named branch must not mask the release tag.
        Git("tag", Prefix + "1.0.2-rc.1");
        Assert.Equal("1.0.1", Select());
        var error = Assert.Throws<InvalidOperationException>(() => CheckedPin());
        Assert.Contains("src/Super.Extensions changed since " + Prefix + "1.0.1", error.Message);
        Assert.Contains("Release M.Super.Extensions first", error.Message);
        Assert.Equal(publicApi, error.Message.Contains("Public API"));
        Assert.Equal("1.0.2-rc.1", CheckedPin("2.0.0-beta.1"));

        Git("tag", Prefix + "1.0.2");
        Assert.Equal("1.0.2", CheckedPin());
    }

    [Theory]
    [InlineData("M.Super.Extensions-v", "Shared", true)]
    [InlineData("M.Super.Cli-v", "Shared", true)]
    [InlineData("M.Super.Extensions.Abstractions-v", "Shared", false)]
    [InlineData("M.Super.Extensions-v", "Shared/Analyzer", true)]
    [InlineData("M.Super.Cli-v", "Shared/Analyzer", false)]
    [InlineData("M.Super.Extensions.Abstractions-v", "Shared/Analyzer", false)]
    [InlineData("M.Super.Guardrails.Activities-v", "Shared/Guardrails", true)]
    [InlineData("M.Super.Guardrails.Activities-v", "Shared", false)]
    [InlineData("M.Super.Guardrails.Activities-v", "Shared/Analyzer", false)]
    [InlineData("M.Super.Extensions-v", "Shared/Guardrails", false)]
    [InlineData("M.Super.Cli-v", "Shared/Guardrails", true)]
    [InlineData("M.Super.Extensions-v", "Shared/Redaction", true)]
    [InlineData("M.Super.DataProtection.Activities-v", "Shared/Redaction", true)]
    [InlineData("M.Super.DataProtection.Activities-v", "Shared", false)]
    [InlineData("M.Super.Extensions.Abstractions-v", "Shared/Redaction", false)]
    [InlineData("M.Super.Cli-v", "Shared/Redaction", false)]
    [InlineData("M.Super.Cli-v", "Shared/Redaction", true, "RedactedText.cs")]
    [InlineData("M.Super.Activities-v", "Shared/Business", true)]
    [InlineData("M.Super.Json.Activities-v", "Shared/Business", true)]
    [InlineData("M.Super.Testing.Activities-v", "Shared/Business", true)]
    [InlineData("M.Super.Coordination.Activities-v", "Shared/Business", true)]
    [InlineData("M.Super.Coordination.Activities-v", "Shared", false)]
    [InlineData("M.Super.Activities-v", "Shared", false)]
    [InlineData("M.Super.Json.Activities-v", "Shared", false)]
    [InlineData("M.Super.Extensions-v", "Shared/Business", false)]
    [InlineData("M.Super.Cli-v", "Shared/Business", false)]
    [InlineData("M.Super.Http.Activities-v", "Shared/OAuth", true)]
    [InlineData("M.Super.Mcp.Activities-v", "Shared/OAuth", true)]
    [InlineData("M.Super.Coordination.Activities-v", "Shared/OAuth", false)]
    [InlineData("M.Super.Coordination.Activities-v", "Shared/Scopes", true)]
    [InlineData("M.Super.Coordination.Activities-v", "Shared/Native", true)]
    [InlineData("M.Super.Messaging.Kafka.Activities-v", "Shared/Native", true)]
    [InlineData("M.Super.Messaging.Activities-v", "Shared/Native", false)]
    [InlineData("M.Super.Mcp.Activities-v", "Shared/Scopes", true)]
    [InlineData("M.Super.Mcp.Activities-v", "Shared/Processes", true)]
    [InlineData("M.Super.CodingAgents.Activities-v", "Shared/Scopes", true)]
    [InlineData("M.Super.CodingAgents.Activities-v", "Shared/Processes", true)]
    [InlineData("M.Super.CodingAgents.Activities-v", "Shared/OAuth", false)]
    [InlineData("M.Super.Http.Activities-v", "Shared/Processes", false)]
    [InlineData("M.Super.Json.Activities-v", "Shared/Files", true)]
    [InlineData("M.Super.Json.Activities-v", "Shared/Yaml", false)]
    [InlineData("M.Super.Banking.Activities-v", "Shared/Files", true)]
    [InlineData("M.Super.Banking.Activities-v", "Shared/Yaml", false)]
    [InlineData("M.Super.Data.Activities-v", "Shared/Files", true)]
    [InlineData("M.Super.Data.Activities-v", "Shared/Yaml", true)]
    [InlineData("M.Super.Data.Activities-v", "Shared", false)]
    [InlineData("M.Super.Edi.Activities-v", "Shared/Files", true)]
    [InlineData("M.Super.Edi.Activities-v", "Shared/Yaml", false)]
    [InlineData("M.Super.Config.Activities-v", "Shared/Yaml", true)]
    [InlineData("M.Super.Config.Activities-v", "Shared/Files", false)]
    [InlineData("M.Super.Governance.Activities-v", "Shared", true)]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Analyzer", true)]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Secrets", true)]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Guardrails", false)]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Processes", true, "PackageLauncher.cs")]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Processes", false)]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Policy", true, "McpServerList.cs")]
    [InlineData("M.Super.Governance.Activities-v", "Shared/Policy", false)]
    [InlineData("M.Super.Extensions-v", "Shared/Secrets", false)]
    [InlineData("M.Super.Extensions.Abstractions-v", "Shared/Secrets", false)]
    [InlineData("M.Super.Extensions.Abstractions-v", "Shared/Secrets", true, "SecretFormats.cs")]
    [InlineData("M.Super.Cli-v", "Shared/Secrets", true)]
    [InlineData("M.Super.Cli-v", "Shared/Secrets", true, "SecretFormats.cs")]
    [InlineData("M.Super.Http.Activities-v", "Shared/OAuthClient", true)]
    [InlineData("M.Super.Http.Activities-v", "Shared/Cloud", false)]
    [InlineData("M.Super.Http.Activities-v", "Shared/Cloud", true, "AwsSignature.cs")]
    [InlineData("M.Super.Mcp.Activities-v", "Shared/OAuthClient", false)]
    [InlineData("M.Super.Audit.Activities-v", "Shared/OAuth", true)]
    [InlineData("M.Super.Audit.Activities-v", "Shared/OAuthClient", true)]
    [InlineData("M.Super.Audit.Activities-v", "Shared/Chain", true)]
    [InlineData("M.Super.Audit.Activities-v", "Shared/Cloud", true)]
    [InlineData("M.Super.Audit.Activities-v", "Shared/Azure", true)]
    [InlineData("M.Super.Audit.Activities-v", "Shared", false)]
    [InlineData("M.Super.Siem.Activities-v", "Shared/OAuth", true)]
    [InlineData("M.Super.Siem.Activities-v", "Shared/OAuthClient", true)]
    [InlineData("M.Super.Siem.Activities-v", "Shared/Azure", true)]
    [InlineData("M.Super.Siem.Activities-v", "Shared/Cloud", false)]
    [InlineData("M.Super.Cli-v", "Shared/Chain", true)]
    [InlineData("M.Super.Cli-v", "Shared/OAuth", false)]
    [InlineData("M.Super.Messaging.Activities-v", "Shared/Scopes", true)]
    [InlineData("M.Super.Messaging.Activities-v", "Shared", false)]
    [InlineData("M.Super.Messaging.Kafka.Activities-v", "Shared/Scopes", false)]
    public void LinkedSourceChangesAffectOnlyPackagesThatCompileThem(string prefix, string directory, bool usesSharedSource,
        string file = "Workflow.cs")
    {
        CommitFirstVersion();
        Git("tag", prefix + "1.0.1");
        string Check() => DependencyPin.Select(_repo.FullName, prefix, "2.0.0", checkSource: true);
        CommitFile(directory, "README.md");
        Assert.Equal("1.0.1", Check());
        CommitFile(directory, file);
        if (usesSharedSource)
            Assert.Contains("changed since", Assert.Throws<InvalidOperationException>(() => Check()).Message);
        else
            Assert.Equal("1.0.1", Check());
    }

    [Theory]
    [InlineData("Super.Extensions.Abstractions")]
    [InlineData("Super.Extensions.Core")]
    public void ToolSourceCheckIncludesEachBundledProject(string project)
    {
        CommitFirstVersion();
        const string prefix = "M.Super.Cli-v";
        Git("tag", prefix + "1.0.1");
        CommitFile("Super.Extensions", "Runtime.cs");
        string Check() => DependencyPin.Select(_repo.FullName, prefix, "1.0.2", checkSource: true);
        Assert.Equal("1.0.1", Check());
        CommitFile(project, "Client.cs");
        Assert.Contains("changed since", Assert.Throws<InvalidOperationException>(() => Check()).Message);
    }

    [Theory]
    [InlineData("M.Super.X-v/../../Other-v")]
    [InlineData("M.Super..X-v")]
    [InlineData("M.Super.X-")]
    [InlineData("Super.X-v")]
    public void SourceCheckRequiresSiblingPrefix(string prefix) =>
        Assert.Throws<ArgumentException>(() => DependencyPin.Select(_repo.FullName, prefix, "", checkSource: true));

    private string CheckedPin(string version = "2.0.0") =>
        DependencyPin.Select(_repo.FullName, Prefix, version, checkSource: true);

    private void CommitFile(string project, string file)
    {
        var directory = _repo.CreateSubdirectory(Path.Combine("src", project));
        File.WriteAllText(Path.Combine(directory.FullName, file), "new contents");
        Git("add", "src");
        Git("commit", "-m", $"Update {project}");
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
