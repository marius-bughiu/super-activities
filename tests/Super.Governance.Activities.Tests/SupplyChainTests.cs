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
    [InlineData("<configuration><packageSources>")]
    [InlineData("<!DOCTYPE x [<!ENTITY a 'b'>]><configuration>&a;</configuration>")]
    public void AFileThatCannotBeReadIsNotSilent(string text)
    {
        Assert.Empty(Messages("SUPER-SUP-001", ("ApprovedFeeds", "x")));
        Write("nuget.config", text);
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
