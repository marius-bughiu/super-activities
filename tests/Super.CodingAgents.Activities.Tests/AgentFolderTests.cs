using Xunit;

namespace Super.CodingAgents.Activities.Tests;

/// <summary>No name of the home folder gets past the check. The home folder of these tests is their own.</summary>
public sealed class AgentFolderTests : IDisposable
{
    private readonly string _root = Path.GetFullPath(Directory.CreateTempSubdirectory("super-agent-folder-").FullName);
    private readonly List<string> _links = [];

    public AgentFolderTests()
    {
        Directory.CreateDirectory(At("users/robot/work"));
        Directory.CreateDirectory(At("users/robot2"));
        Link("to-work", "users/robot/work");
        Link("to-home", "users/robot");
        Link("to-users", "users");
        Link("users/robot2/again", "to-users/robot");
        Link("to-drive", Path.GetPathRoot(_root)!);
    }

    public void Dispose()
    {
        // The links go first, so that nothing behind them can be deleted.
        _links.ForEach(Agent.Unlink);
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("users/robot")]
    [InlineData("users")]
    [InlineData("to-home")]
    [InlineData("to-users")]
    [InlineData("to-users/robot")]
    // Here the folder above the link and the one above its target are links too.
    [InlineData("to-users/robot2/again")]
    [InlineData("to-drive")]
    public void ALinkDoesNotHideTheHomeFolder(string folder)
    {
        Assert.Contains("home folder", Refuse(At(folder), "users/robot"));
        // The profiles can be on another drive, with a link at their usual place.
        Assert.Contains("home folder", Refuse(At(folder), "to-users/robot"));
    }

    [Fact]
    public void AFolderWithALinkInThePathOfTheHomeFolderIsAboveIt()
    {
        Directory.CreateDirectory(At("other/robot"));
        Link("users/elsewhere", "other");
        // Neither target is above the other one, but the user finds the home folder below this folder.
        Assert.Contains("home folder", Refuse(At("to-users"), "to-users/elsewhere/robot"));
        Assert.Equal(At("to-users"), AgentFolder.Check(At("to-users"), At("other/robot")));
    }

    [Theory]
    [InlineData("near/up")]
    [InlineData("near/../../users/robot")]
    public void ARelativeLinkStartsAtItsOwnFolder(string target)
    {
        if (OperatingSystem.IsWindows()) return; // A junction has a full path.
        Directory.CreateDirectory(At("other/deep"));
        Directory.CreateSymbolicLink(At("near"), "other/deep");
        Directory.CreateSymbolicLink(At("other/deep/up"), "../../users/robot");
        Directory.CreateSymbolicLink(At("start"), target);
        Assert.True(Directory.Exists(At("start/work")));
        Assert.Contains("home folder", Refuse(At("start"), "users/robot"));
    }

    [Theory]
    [InlineData("users/robot/work")]
    [InlineData("users/robot2")]
    [InlineData("to-work")]
    [InlineData("to-users/robot/work")]
    public void AFolderWithWorkKeepsItsPath(string folder) =>
        Assert.Equal(At(folder), AgentFolder.Check(At(folder) + Path.DirectorySeparatorChar, At("users/robot")));

    [Fact]
    public void AHomeFolderThatNobodyCanReachStopsNothing()
    {
        Assert.Equal(At("to-work"), AgentFolder.Check(At("to-work"), ""));
        Assert.Equal(At("to-work"), AgentFolder.Check(At("to-work"), At("missing/robot")));
        if (OperatingSystem.IsWindows()) return; // Windows itself gives up on a circle.
        Link("circle", "circle");
        Assert.Equal(At("to-work"), AgentFolder.Check(At("to-work"), At("circle/robot")));
    }

    // On Windows these are other names of the same folder.
    [Theory]
    [InlineData(@"\\?\")]
    [InlineData(@"\\.\")]
    [InlineData(@"\??\")]
    public void AFolderNeedsItsUsualName(string start) => Refuse(start + At("users/robot"), "users/robot");

    private string At(string path) => Path.GetFullPath(Path.Combine(_root, path));

    private string Refuse(string folder, string home) => Assert.Throws<CodingAgentException>(() => AgentFolder.Check(folder, At(home))).Message;

    private void Link(string name, string target) => _links.Add(Agent.Link(At(name), At(target)));
}
