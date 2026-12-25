using Xunit;

namespace Super.Governance.Activities.Tests;

public sealed class SupplyChainTests : IDisposable
{
    private const string Feeds = """
        <configuration>
          <packageSources>
            <add key="before" value="https://before.example.com/index.json" />
            <clear />
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json/" />
            <add key="team" value="https://packages.example.com/key-sentinel/index.json" />
            <add key="old" value="https://old.example.com/index.json" />
            <add key="disk" value="../packages" />
          </packageSources>
          <disabledPackageSources><add key="old" value="true" /></disabledPackageSources>
        </configuration>
        """;
    private readonly string _folder = Directory.CreateTempSubdirectory("super-governance-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(_folder, name), text);

    private string[] Messages(string id, params (string, string?)[] parameters) =>
        RuleRunner.Run(id, RuleRunner.Project(_folder), parameters).Messages.ToArray();

    [Fact]
    public void ReportsEachEnabledFeedThatThePolicyDoesNotApprove()
    {
        Write("NuGet.Config", Feeds);
        Assert.Equal(
        [
            "NuGet.Config: the feed team on packages.example.com is not approved.",
            "NuGet.Config: the feed disk on a local folder is not approved.",
        ], Messages("SUPER-SUP-001", ("ApprovedFeeds", "https://api.nuget.org/v3/index.json")));
        Assert.Empty(Messages("SUPER-SUP-001", ("ApprovedFeeds", "HTTPS://api.nuget.org/*, https://packages.example.com/*; ../packages")));
        Assert.Single(Messages("SUPER-SUP-001", ("ApprovedFeeds", "https://api.nuget.org/*"), ("Suppressions", "nuget.config|team")));
        // Without a list the rule does not know what to report.
        Assert.Empty(Messages("SUPER-SUP-001"));
        Assert.Empty(Messages("SUPER-SUP-001", ("ApprovedFeeds", " , ")));
    }

    [Theory]
    [InlineData(@"C:\Packages\shared", @"C:\Packages\*", true)]
    [InlineData(@"C:\Packages\shared\", @"c:\packages\shared", true)]
    [InlineData(@"\\server\feeds\team", @"\\server\feeds\*", true)]
    [InlineData(@"C:\Packages\shared", "C:/Packages/*", true)]
    [InlineData(@"C:\Other\shared", @"C:\Packages\*", false)]
    public void APatternForAWindowsFolderMatches(string feed, string approved, bool matches)
    {
        Write("nuget.config", $"""<configuration><packageSources><add key="disk" value="{feed}" /></packageSources></configuration>""");
        Assert.Equal(matches ? 0 : 1, Messages("SUPER-SUP-001", ("ApprovedFeeds", approved)).Length);
    }

    [Theory]
    [InlineData("../packages")]
    [InlineData(@"..\packages\")]
    [InlineData("./x/../../packages")]
    public void ARelativeFolderCountsFromTheConfiguration(string feed)
    {
        Write("nuget.config", $"""<configuration><packageSources><add key="disk" value="{feed}" /></packageSources></configuration>""");
        string parent = Path.GetDirectoryName(_folder)!;
        foreach (string approved in new[] { Path.Combine(parent, "packages"), Path.Combine(parent, "pack*"), "../packages", @"..\*", "*/packages" })
            Assert.Empty(Messages("SUPER-SUP-001", ("ApprovedFeeds", approved)));
        foreach (string approved in new[] { Path.Combine(parent, "other"), Path.Combine(_folder, "*"), "packages", "./*" })
            Assert.Single(Messages("SUPER-SUP-001", ("ApprovedFeeds", approved)));
    }

    [Theory]
    [InlineData(@"C:\Packages\..\Other", @"C:\Packages\*", false)]
    [InlineData("/packages/../other", "/packages/*", false)]
    [InlineData("packages/../../other", "packages/*", false)]
    [InlineData("https://packages.example.com/team/../other/index.json", "https://packages.example.com/team/*", false)]
    [InlineData("https://packages.example.com/team/%2e%2e/other/index.json", "https://packages.example.com/team/*", false)]
    [InlineData("https://packages.example.com/other/../team/index.json", "https://packages.example.com/team/*", true)]
    [InlineData("https://packages.example.com:443/My Team/index.json", "https://packages.example.com/My%20Team/*", true)]
    [InlineData("https://packages.example.com/team/index.json", "https://*.example.com/*", true)]
    // The case of a path can lead to another feed. The one of a scheme, a host or a folder cannot.
    [InlineData("https://packages.example.com/Team/index.json", "https://packages.example.com/team/index.json", false)]
    [InlineData("https://packages.example.com/Team/index.json", "https://packages.example.com/team/*", false)]
    [InlineData("https://packages.example.com/index.json?feed=Team", "https://packages.example.com/index.json?feed=team", false)]
    [InlineData("https://PACKAGES.example.com/Team/index.json", "HTTPS://Packages.Example.com/Team/*", true)]
    [InlineData("https://packages.example.com/Team/index.json", "HTTPS://*.Example.com/Team/*", true)]
    [InlineData("https://packages.example.com/Team/index.json", "HTTPS://*.Example.com/team/*", false)]
    [InlineData("Packages/Team", "packages/team", true)]
    [InlineData("file:///C:/Packages/team", @"c:\packages\*", true)]
    [InlineData("file:///C:/Packages/team", @"C:\Packages\*", true)]
    [InlineData("packages/team", "packages/*", true)]
    [InlineData("packages/team", "*", true)]
    // A slash at the end of a path means nothing. In a query it can select another feed.
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://packages.example.com/index.json?feed=team", false)]
    [InlineData("https://packages.example.com/index.json?feed=team", "https://packages.example.com/index.json?feed=team/", false)]
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://*.example.com/index.json?feed=team", false)]
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://*.example.com/index.json?feed=team/", true)]
    [InlineData("https://packages.example.com/index.json?feed=team", "https://packages.example.com/index.json/?feed=team", true)]
    // Here the question mark is a wildcard.
    [InlineData("https://packages.example.com/team1", "https://packages.example.com/team?/", true)]
    public void ComparesTheAddressThatNuGetUses(string feed, string approved, bool matches)
    {
        Write("nuget.config", $"""<configuration><packageSources><add key="team" value="{feed}" /></packageSources></configuration>""");
        Assert.Equal(matches ? 0 : 1, Messages("SUPER-SUP-001", ("ApprovedFeeds", approved)).Length);
    }

    // The expected feeds are those that NuGet.Configuration 7.6.0 returns for the same file, except for the value "false".
    [Theory]
    [InlineData("<add key='team' value='true'/><clear/>", "team other")]
    [InlineData("<clear/><add key='team' value='true'/>", "other")]
    [InlineData("<clear/><add key='team' value='true'/><clear/>", "other")]
    [InlineData("<add key='team' value='true'/><clear/><add key='team' value='true'/>", "team other")]
    [InlineData("<add key='TEAM' value='true'/><add key='team' value='true'/>", "team other")]
    [InlineData("<Add key='team' value='TRUE'/>", "other")]
    [InlineData("<add key='TEAM' value='true'/>", "team other")]
    [InlineData("<add key='team' value='false'/>", "team other")]
    [InlineData("<add key='team' value='true'/><remove key='team'/>", "other")]
    [InlineData("</disabledPackageSources><disabledPackageSources><add key='team' value='true'/>", "team other")]
    public void ReadsDisabledFeedsLikeNuGet(string disabled, string reported) => Assert.Equal(reported, Reported($"""
        <configuration>
          <packageSources><add key="team" value="https://a.example.com/index.json"/><add key="other" value="https://b.example.com/index.json"/></packageSources>
          <disabledPackageSources>{disabled}</disabledPackageSources>
        </configuration>
        """));

    [Theory]
    [InlineData("<packageSources>{0}<clear/>{1}</packageSources>", "other")]
    [InlineData("<packageSources>{0}<Clear/>{1}</packageSources>", "other")]
    [InlineData("<packageSources><clear/>{0}<clear/>{1}</packageSources>", "team other")]
    [InlineData("<packageSources>{0}<clear/>{0}{1}</packageSources>", "other")]
    [InlineData("<packageSources><add key='team' value='x'/><clear/>{0}{1}</packageSources>", "team other")]
    [InlineData("<packageSources>{0}</packageSources><packageSources><clear/>{1}</packageSources>", "team")]
    [InlineData("<group><packageSources>{0}</packageSources></group><packageSources>{1}</packageSources>", "other")]
    [InlineData("<x:packageSources xmlns:x='urn:x'>{0}</x:packageSources>", "team")]
    [InlineData("<PackageSources>{0}</PackageSources>", "")]
    [InlineData("<packageSources/>", "")]
    public void ReadsFeedsLikeNuGet(string sections, string reported) => Assert.Equal(reported, Reported("<configuration>" + string.Format(sections,
        "<Add key='team' value='https://a.example.com/index.json'/>", "<add key='other' value='https://b.example.com/index.json'/>") + "</configuration>"));

    // Two entries with one name. The letter is the host of the one that NuGet uses.
    [Theory]
    [InlineData("key='team'", "key='team' protocolVersion='3'", "b")]
    [InlineData("key='team' protocolVersion='3'", "key='team'", "a")]
    [InlineData("key='team' protocolVersion='1'", "key='Team'", "b")]
    [InlineData("key='team' protocolVersion='3'", "key='team' protocolVersion='3'", "a")]
    [InlineData("key='team' protocolVersion='3'", "key='team' protocolVersion='4'", "a")]
    [InlineData("key='team' protocolVersion='4'", "key='team' protocolVersion='3'", "a")]
    [InlineData("key='team' protocolVersion='x'", "key='team' protocolVersion='2'", "a")]
    [InlineData("key='team'", "key='team' ProtocolVersion='%SUPER_TEST_PROTOCOL%'", "b")]
    [InlineData("key='team'", "key='off' protocolVersion='3'", "a")]
    [InlineData("key='off'", "key='OFF' protocolVersion='3'", "b")]
    [InlineData("key='OFF'", "key='off' protocolVersion='3'", "")]
    public void ReportsOnlyTheFeedThatNuGetUses(string first, string second, string reported)
    {
        Environment.SetEnvironmentVariable("SUPER_TEST_PROTOCOL", "3");
        try
        {
            Assert.Equal(reported, Reported($"""
                <configuration>
                  <packageSources><add {first} value="https://a/index.json"/><add {second} value="https://b/index.json"/></packageSources>
                  <disabledPackageSources><add key="off" value="true"/></disabledPackageSources>
                </configuration>
                """, word: 5));
        }
        finally { Environment.SetEnvironmentVariable("SUPER_TEST_PROTOCOL", null); }
    }

    private string Reported(string configuration, int word = 3)
    {
        Write("nuget.config", configuration);
        return string.Join(' ', Messages("SUPER-SUP-001", ("ApprovedFeeds", "x")).Select(message => message.Split(' ')[word]));
    }

    [Fact]
    public void ReplacesVariablesInTheAddressOfAFeed()
    {
        const string name = "SUPER_TEST_FEED_ROOT";
        Environment.SetEnvironmentVariable(name, @"C:\Packages\shared");
        try
        {
            Write("nuget.config", $"<configuration><packageSources><add key='disk' value='%{name}%\\team'/></packageSources></configuration>");
            Assert.Empty(Messages("SUPER-SUP-001", ("ApprovedFeeds", "C:/Packages/*")));
            Assert.Equal(["nuget.config: the feed disk on a local folder is not approved."], Messages("SUPER-SUP-001", ("ApprovedFeeds", "C:/Other/*")));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [Fact]
    public void ReadsTheFileThatNuGetPrefers()
    {
        Write("NuGet.Config", "<configuration><packageSources><add key='ignored' value='https://a.example.com/index.json'/></packageSources></configuration>");
        // Windows and macOS have one file for both names.
        Assert.Equal("used", Reported("<configuration><packageSources><add key='used' value='https://b.example.com/index.json'/></packageSources></configuration>"));
    }

    [Theory]
    [InlineData("<configuration><packageSources>")]
    [InlineData("<!DOCTYPE x [<!ENTITY a 'b'>]><configuration>&a;</configuration>")]
    public void AFileThatCannotBeReadIsNotSilent(string text)
    {
        Assert.Empty(Messages("SUPER-SUP-001", ("ApprovedFeeds", "x")));
        Write("nuget.config", text);
        Assert.Equal(["nuget.config: the file could not be read. Check its feeds yourself."], Messages("SUPER-SUP-001", ("ApprovedFeeds", "x")));
    }

    // NuGet reads the file behind the link.
    [Fact]
    public void ALinkToTheFeedsIsNotSilent()
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        Write("feeds.xml", "<configuration><packageSources><add key='team' value='https://b.example.com/index.json'/></packageSources></configuration>");
        File.CreateSymbolicLink(Path.Combine(_folder, "nuget.config"), "feeds.xml");
        Assert.Equal(["nuget.config: the file could not be read. Check its feeds yourself."], Messages("SUPER-SUP-001", ("ApprovedFeeds", "x")));
    }

    [Theory]
    [InlineData("[1.2.3-beta.1]", true)]
    [InlineData("1.2.3-preview", true)]
    [InlineData("1.0.0-*", true)]
    [InlineData("[1.0.0, 2.0.0-rc)", true)]
    [InlineData("[1.2.3]", false)]
    [InlineData("1.*", false)]
    [InlineData("1.2.3+build-5", false)]
    public void ReportsAPrereleaseVersionInAProductionProject(string version, bool prerelease)
    {
        Write("project.json", $$"""{ "name": "Orders", "dependencies": { "UiPath.System.Activities": "[26.10.2]", "Contoso.Shared": "{{version}}" } }""");
        string[] expected = prerelease ? [$"project.json: Contoso.Shared {version} is a prerelease version in a production project."] : [];
        Assert.Equal(expected, Messages("SUPER-SUP-002", ("ProductionProjects", "*")));
        Assert.Equal(expected, Messages("SUPER-SUP-002", ("ProductionProjects", "Billing, ord*")));
        Assert.Empty(Messages("SUPER-SUP-002", ("ProductionProjects", "Billing")));
        Assert.Empty(Messages("SUPER-SUP-002", ("ProductionProjects", "*"), ("Suppressions", "project.json|Contoso.*")));
        Assert.Empty(Messages("SUPER-SUP-002"));
    }

    [Fact]
    public void AProjectWithoutDependenciesOrWithoutAReadableFileNeverPassesByMistake()
    {
        Write("project.json", """{ "name": "Orders" }""");
        Assert.Empty(Messages("SUPER-SUP-002", ("ProductionProjects", "*")));
        Write("project.json", "{");
        Assert.Equal(["project.json: the file could not be read. Check its versions yourself."], Messages("SUPER-SUP-002", ("ProductionProjects", "*")));
        Assert.Empty(RuleRunner.Run("SUPER-SUP-002", RuleRunner.Project(), ("ProductionProjects", "*")).Messages);
        Assert.Empty(RuleRunner.Run("SUPER-SUP-001", RuleRunner.Project(), ("ApprovedFeeds", "x")).Messages);
    }

    // tools/robot-checks/rules.py expects the same finding from the UiPath CLI.
    [Fact]
    public void TheFeedForTheCliIsReported()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Cli", "Data", "feeds.config"), Path.Combine(_folder, "nuget.config"));
        Assert.Equal(["nuget.config: the feed nuget.org on api.nuget.org is not approved."],
            Messages("SUPER-SUP-001", ("ApprovedFeeds", "https://packages.contoso.com/*")));
    }
}
