using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Cli.Provenance;
using Super.Cli.Tests.Review;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Provenance;

public sealed class ProvenanceTests : IDisposable
{
    private const string Agent = "Add a step\n\nCo-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>";
    private readonly ReviewFixture _fixture = new();
    private readonly string _base;

    public ProvenanceTests()
    {
        _fixture.Git("init", "--quiet", "--initial-branch", "main");
        _fixture.Write("Main.xaml", "one\n");
        _fixture.Write("Other.xaml", "other\n");
        _base = _fixture.Commit("Start");
    }

    public void Dispose() => _fixture.Dispose();

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static JsonObject Entry(string path, string content, string? reviewer = "employee-7", string agent = "claude-code", string? kind = null)
    {
        var entry = new JsonObject { ["path"] = path, ["sha256"] = Hash(content), ["agent"] = agent };
        if (kind != null) entry["kind"] = kind;
        if (reviewer != null) entry["reviewer"] = reviewer;
        return entry;
    }

    private string Record(params JsonObject[] entries)
    {
        string json = new JsonObject { ["version"] = 1, ["files"] = new JsonArray([.. entries.Select(entry => entry.DeepClone())]) }.ToJsonString();
        _fixture.Write(".super/provenance.json", json);
        return json;
    }

    /// <summary>One line per file: path, state of the review and agent.</summary>
    private async Task<string[]> CheckAsync(string first, params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await ProvenanceCommand.RunAsync(["provenance", "check", first, "HEAD", "--repository", _fixture.Root, "--format", "json", .. options], output, error, CancellationToken.None);
        if (exit == 2) return [error.ToString().Trim()];
        var report = JsonDocument.Parse(output.ToString()).RootElement;
        Assert.Equal(exit == 0, report.GetProperty("passed").GetBoolean());
        string[] files = [.. report.GetProperty("files").EnumerateArray().Select(file => $"{file.GetProperty("path")} {file.GetProperty("review")} {file.GetProperty("agent")}")];
        Assert.Equal(exit == 0, files.All(file => file.Contains(" reviewed ")));
        return [.. files, .. report.GetProperty("deleted").EnumerateArray().Select(path => $"deleted {path}")];
    }

    [Fact]
    public async Task EachVersionOfAFileNeedsItsOwnReview()
    {
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit("A person changes it");
        Assert.Empty(await CheckAsync(_base));

        _fixture.Write("Main.xaml", "three\n");
        string agent = _fixture.Commit(Agent);
        Assert.Equal(["Main.xaml missing claude-code"], await CheckAsync(_base));

        Record(Entry("Main.xaml", "two\n"));
        _fixture.Commit("Review the wrong version");
        Assert.Equal(["Main.xaml otherContent claude-code"], await CheckAsync(_base));

        Record(Entry("Main.xaml", "two\n"), Entry("Main.xaml", "three\n"));
        string reviewed = _fixture.Commit("Review Main.xaml");
        Assert.Equal(["Main.xaml reviewed claude-code"], await CheckAsync(_base));

        // Also a person's change to a file with an entry.
        _fixture.Write("Main.xaml", "four\n");
        _fixture.Commit("A person changes it again");
        Assert.Equal(["Main.xaml otherContent claude-code"], await CheckAsync(_base));
        Assert.Equal(["Main.xaml otherContent claude-code"], await CheckAsync(reviewed));

        string text = await ReviewFixture.ProvenanceAsync(1, _base, "HEAD", "--repository", _fixture.Root);
        Assert.Equal($$"""
            Checked 5 commits. 1 of them names a coding agent.
            0 of 1 file from a coding agent have a review.

            Main.xaml: The review is for another version. The file changed after it.
              agent claude-code, commit {{agent[..12]}}
              sha256 {{Hash("four\n")}}

            A person reviews each file, adds an entry like this to the files in .super/provenance.json, fills in the
            reviewer and commits it without a coding agent. The name stays in the history. An ID works too.
              { "path": "Main.xaml", "sha256": "{{Hash("four\n")}}", "agent": "claude-code", "reviewer": "" }

            """.ReplaceLineEndings("\n"), text);
    }

    [Theory]
    [InlineData("Claude", "agentReviewer")]
    [InlineData("claude-opus-5-6", "agentReviewer")]
    [InlineData("Jo Example <noreply@openai.com>", "agentReviewer")]
    [InlineData("Copilot", "agentReviewer")]
    [InlineData("reviewer[bot]", "agentReviewer")]
    [InlineData("AI", "agentReviewer")]
    [InlineData("in-house-agent", "agentReviewer")]
    [InlineData("In-House-Agent <ci@example.com>", "agentReviewer")]
    [InlineData("in-house-agent:v2", "agentReviewer")]
    [InlineData("Jo Example <in-house-agent>", "agentReviewer")]
    [InlineData("House-Model-3 <ci@example.com>", "agentReviewer")]
    [InlineData("claude-code:claude-opus-5-6 <ci@example.com>", "agentReviewer")]
    [InlineData("in-house-agent-team <ci@example.com>", "reviewed")]
    [InlineData("Claude Monet", "reviewed")]
    [InlineData("Jo Example <jo@example.com>", "reviewed")]
    [InlineData("4711", "reviewed")]
    public async Task AnAgentIsNoReviewer(string reviewer, string state)
    {
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit("Change it\n\nAssisted-by: in-house-agent:v2");
        var entry = Entry("Main.xaml", "two\n", reviewer, "in-house-agent <agent@example.com>");
        entry["model"] = "house-model-3";
        Record(entry);
        _fixture.Commit("Review");
        Assert.Equal([$"Main.xaml {state} in-house-agent"], await CheckAsync(_base));
        // The commit names the agent, also if the entry has another name for it.
        entry["agent"] = "somebody";
        Record(entry);
        _fixture.Commit("Rename the agent");
        Assert.Equal([$"Main.xaml {state} in-house-agent"], await CheckAsync(_base));
    }

    [Fact]
    public async Task NoneOfSeveralAgentsIsAReviewer()
    {
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit(Agent + "\nAssisted-by: first:v2");
        _fixture.Write("Main.xaml", "three\n");
        _fixture.Commit("Change it\n\nAssisted-by: second:v2");
        foreach (string agent in new[] { "first", "second", "third" })
        {
            Record(Entry("Main.xaml", "three\n", agent), Entry("Old.xaml", "old\n", null, "third"));
            _fixture.Commit("Review");
            Assert.Equal(["Main.xaml agentReviewer second"], await CheckAsync(_base));
        }
        Record(Entry("Main.xaml", "three\n"));
        _fixture.Commit("Review it");
        Assert.Equal(["Main.xaml reviewed second"], await CheckAsync(_base));
    }

    [Fact]
    public async Task AnEntryOfTheTargetCountsAfterTheMerge()
    {
        _fixture.Git("checkout", "--quiet", "-b", "feature");
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit("A person changes it");
        _fixture.Git("checkout", "--quiet", "main");
        Record(Entry("Main.xaml", "one\n"));
        string target = _fixture.Commit("Declare the file");
        _fixture.Git("checkout", "--quiet", "feature");
        Assert.Empty(await CheckAsync("main"));

        // An up-to-date branch and the range of a release both have the entry.
        _fixture.Git("merge", "--quiet", "--no-edit", "main");
        Assert.Equal(["Main.xaml otherContent claude-code"], await CheckAsync(target));
        Assert.Equal(["Main.xaml otherContent claude-code"], await CheckAsync(_base));
    }

    [Fact]
    public async Task GitStopsWhenItsAnswerIsTooLong()
    {
        // Git still has input to read and output to write, and both are larger than a pipe.
        string input = string.Concat(Enumerable.Repeat(_base + "\n", 200_000));
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => GitRepository.RunAsync(GitRepository.Command(_fixture.Root, "cat-file", "--batch-check"),
            "Git failed.", stop.Token, input, limit: 1000));
        Assert.Contains("too long", error.Message);
    }

    [Fact]
    public async Task AReviewFromAnAgentsCommitDoesNotCount()
    {
        _fixture.Write("Main.xaml", "two\n");
        Record(Entry("Main.xaml", "two\n"));
        string both = _fixture.Commit(Agent);
        Assert.Equal(["Main.xaml agentCommit claude-code"], await CheckAsync(_base));
        // A squash merge looks the same. Only its own check may accept it.
        Assert.Equal(["Main.xaml reviewed claude-code"], await CheckAsync(_base, "--squashed"));
        // Another entry in the same file does not confirm the first one.
        Record(Entry("Main.xaml", "two\n"), Entry("Other.xaml", "other\n"));
        _fixture.Commit("A person adds another review");
        Assert.Equal(["Main.xaml agentCommit claude-code"], await CheckAsync(_base));
        // The target branch has it already, so somebody accepted it.
        _fixture.Write("Main.xaml", "three\n");
        _fixture.Commit(Agent);
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Write("New.xaml", "new\n");
        _fixture.Commit(Agent);
        Assert.Equal(["New.xaml missing claude-code"], await CheckAsync(both));
    }

    [Fact]
    public async Task AnEntryMarksAFileWithoutATrailer()
    {
        Record(Entry("Main.xaml", "one\n", null, "gemini-cli"));
        _fixture.Write("Main.xaml", "one\n");
        string declared = _fixture.Commit("Declare it");
        // The content is older than the range.
        Assert.Empty(await CheckAsync(_base));
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit("Change it");
        Assert.Equal(["Main.xaml missing gemini-cli"], await CheckAsync(_base));
        // Without its entry the file would look like the work of a person.
        Record();
        _fixture.Commit("Remove the entry");
        Assert.Equal(["Main.xaml missing gemini-cli"], await CheckAsync(declared));
    }

    [Fact]
    public async Task RenamesDeletionsAndRevertsHaveAResult()
    {
        string content = string.Concat(Enumerable.Range(1, 50).Select(line => $"line {line}\n"));
        _fixture.Write("Long.xaml", content);
        string before = _fixture.Commit("Add a long file");
        _fixture.Write("Long.xaml", content + "agent\n");
        _fixture.Commit(Agent);
        _fixture.Git("mv", "Long.xaml", "Moved.xaml");
        _fixture.Git("rm", "--quiet", "Other.xaml");
        _fixture.Commit("A person moves it");
        Assert.Equal(["Moved.xaml missing claude-code"], await CheckAsync(before));

        Record(Entry("Long.xaml", content + "agent\n"));
        _fixture.Commit("Review the old name");
        Assert.Equal(["Moved.xaml missing claude-code"], await CheckAsync(before));
        Record(Entry("Moved.xaml", content + "agent\n"));
        _fixture.Commit("Review the new name");
        Assert.Equal(["Moved.xaml reviewed claude-code"], await CheckAsync(before));

        string moved = _fixture.Git("rev-parse", "HEAD");
        _fixture.Git("rm", "--quiet", "Main.xaml");
        string removed = _fixture.Commit(Agent);
        Assert.Equal(["deleted Main.xaml"], await CheckAsync(moved));
        Assert.Contains("Removed by a coding agent", await ReviewFixture.ProvenanceAsync(0, moved, "HEAD", "--repository", _fixture.Root));
        // Back to the content of the target branch.
        _fixture.Git("revert", "--no-edit", removed);
        Assert.Empty(await CheckAsync(moved));
    }

    [Fact]
    public async Task MergesCountOnlyForTheirOwnChanges()
    {
        _fixture.Git("switch", "--quiet", "--create", "feature");
        _fixture.Write("Feature.xaml", "feature\n");
        _fixture.Commit("A person adds a file");
        _fixture.Git("switch", "--quiet", "main");
        _fixture.Write("Main.xaml", "agent\n");
        string main = _fixture.Commit(Agent);
        _fixture.Git("switch", "--quiet", "feature");
        // An agent merges the target branch. It wrote nothing.
        _fixture.Git("merge", "--quiet", "--message", Agent, "main");
        Assert.Empty(await CheckAsync(main));
        Assert.Equal(["Main.xaml missing claude-code"], await CheckAsync(_base));

        // An agent resolves a conflict.
        _fixture.Git("switch", "--quiet", "main");
        _fixture.Write("Feature.xaml", "main\n");
        main = _fixture.Commit("A person adds the same name");
        _fixture.Git("switch", "--quiet", "feature");
        Assert.ThrowsAny<Exception>(() => _fixture.Git("merge", "--quiet", "main"));
        _fixture.Write("Feature.xaml", "both\n");
        _fixture.Commit("Merge\n\nAssisted-by: LLM");
        Assert.Equal(["Feature.xaml missing LLM"], await CheckAsync(main));
        Record(Entry("Feature.xaml", "both\n"));
        _fixture.Commit("Review");
        Assert.Equal(["Feature.xaml reviewed LLM"], await CheckAsync(main));

        // The review arrives through a merge that names an agent.
        _fixture.Git("switch", "--quiet", "--create", "next");
        _fixture.Git("switch", "--quiet", "main");
        _fixture.Git("merge", "--quiet", "--no-ff", "--message", Agent, "next");
        Assert.Equal(["Feature.xaml reviewed LLM"], await CheckAsync(main));
    }

    [Fact]
    public async Task AMergeThatLeavesOutAChangeNeedsAReview()
    {
        _fixture.Git("switch", "--quiet", "--create", "feature");
        _fixture.Write("Feature.xaml", "feature\n");
        string feature = _fixture.Commit("A person adds a file");
        _fixture.Git("switch", "--quiet", "main");
        _fixture.Write("Main.xaml", "fixed\n");
        string main = _fixture.Commit("A person fixes it");

        // The result equals one side in all these cases, and the other side had changed the file.
        _fixture.Git("switch", "--quiet", "--create", "ours", "feature");
        _fixture.Git("merge", "--quiet", "--strategy", "ours", "--message", Agent, "main");
        Assert.Equal(["Main.xaml missing claude-code"], await CheckAsync("main"));
        // The other way around, the merge leaves out the new file of the feature.
        _fixture.Git("switch", "--quiet", "--create", "other", "main");
        _fixture.Git("merge", "--quiet", "--strategy", "ours", "--message", Agent, "feature");
        Assert.Equal(["deleted Feature.xaml"], await CheckAsync(feature));

        _fixture.Git("switch", "--quiet", "feature");
        _fixture.Write("Main.xaml", "conflict\n");
        _fixture.Commit("A person changes the same line");
        Assert.ThrowsAny<Exception>(() => _fixture.Git("merge", "--quiet", "main"));
        _fixture.Git("checkout", "--ours", "Main.xaml");
        _fixture.Commit(Agent);
        Assert.Equal(["Main.xaml missing claude-code"], await CheckAsync(main));
        Record(Entry("Main.xaml", "conflict\n"));
        _fixture.Commit("Review");
        Assert.Equal(["Main.xaml reviewed claude-code"], await CheckAsync(main));

        // The same merge by a person.
        _fixture.Git("switch", "--quiet", "--create", "person", feature);
        _fixture.Git("merge", "--quiet", "--strategy", "ours", "--message", "Merge", "main");
        Assert.Empty(await CheckAsync(main));

        // A merge of three branches, and one with a history that has nothing in common.
        _fixture.Git("switch", "--quiet", "--create", "third", _base);
        _fixture.Write("Third.xaml", "third\n");
        _fixture.Commit("A person adds a third file");
        _fixture.Git("switch", "--quiet", "--create", "clean", feature);
        _fixture.Git("merge", "--quiet", "--message", Agent, "main", "third");
        Assert.Empty(await CheckAsync(main));
        _fixture.Git("switch", "--quiet", "--orphan", "elsewhere");
        _fixture.Write("Main.xaml", "elsewhere\n");
        _fixture.Write("Else.xaml", "elsewhere\n");
        _fixture.Commit("Start again");
        _fixture.Git("switch", "--quiet", "clean");
        _fixture.Git("merge", "--quiet", "--strategy", "ours", "--allow-unrelated-histories", "--message", Agent, "elsewhere");
        Assert.Equal(["Main.xaml missing claude-code"], await CheckAsync(_base));
    }

    [Fact]
    public async Task ARenameKeepsTheMarkOfAnEntry()
    {
        _fixture.Write("Orders/Main.xaml", "one\ntwo\nthree\nfour\nfive\n");
        _fixture.Write("Orders/Person.xaml", "a person wrote this\n");
        Record(Entry("Orders/Main.xaml", "one\ntwo\nthree\nfour\nfive\n"));
        string reviewed = _fixture.Commit("Add a reviewed file");
        Assert.Equal(["Orders/Main.xaml reviewed claude-code"], await CheckAsync(_base));

        // No commit in the range names an agent.
        _fixture.Git("mv", "Orders", "Sales");
        _fixture.Commit("Rename the folder");
        Assert.Equal(["Sales/Main.xaml missing claude-code"], await CheckAsync(reviewed));
        _fixture.Write("Sales/Main.xaml", "one\ntwo\nthree\nfour\nsix\n");
        _fixture.Commit("Change it");
        _fixture.Git("mv", "Sales/Main.xaml", "Sales/Start.xaml");
        _fixture.Commit("Rename it again");
        Assert.Equal(["Sales/Start.xaml missing claude-code"], await CheckAsync(reviewed));
        Assert.Equal(["Sales/Start.xaml missing claude-code"], (await CheckAsync(_base)).Where(line => !line.Contains("reviewed")));
        Record(Entry("Sales/Start.xaml", "one\ntwo\nthree\nfour\nsix\n"));
        _fixture.Commit("Review the new name");
        Assert.Equal(["Sales/Start.xaml reviewed claude-code"], await CheckAsync(reviewed));

        // An entry without a reviewer, added and left behind in the same range.
        string start = _fixture.Git("rev-parse", "HEAD");
        Record(Entry("Sales/Start.xaml", "one\ntwo\nthree\nfour\nsix\n"), Entry("New.xaml", "new\n", null, "gemini-cli"));
        _fixture.Write("New.xaml", "new\n");
        _fixture.Commit("Declare a file");
        _fixture.Git("mv", "New.xaml", "Newer.xaml");
        _fixture.Commit("Rename it");
        Assert.Equal(["Newer.xaml missing gemini-cli"], await CheckAsync(start));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMarkOnANewFileDoesNotReachTheOldOne(bool replaced)
    {
        // Git reports a rename to a new name. It reports none if the new name existed before.
        string old = replaced ? "Main.xaml" : "B.xaml";
        _fixture.Write("A.xaml", "a person\nwrote\nthis\n");
        string start = _fixture.Commit("A person adds a file");
        _fixture.Git("mv", "--force", "A.xaml", old);
        _fixture.Commit("A person renames it");
        _fixture.Write("A.xaml", "another\nfile\n");
        _fixture.Commit("A person uses the name again");
        Assert.Empty(await CheckAsync(start));

        _fixture.Write("A.xaml", "another\nfile\nagent\n");
        _fixture.Commit(Agent);
        Assert.Equal(["A.xaml missing claude-code"], await CheckAsync(start));
        Record(Entry("A.xaml", "another\nfile\nagent\n"));
        _fixture.Commit("Review it");
        Assert.Equal(["A.xaml reviewed claude-code"], await CheckAsync(start));

        // The next rename takes the mark along, and the old file is still free of it.
        _fixture.Git("mv", "A.xaml", "C.xaml");
        _fixture.Commit("Rename the new file");
        Assert.Equal(["C.xaml missing claude-code"], await CheckAsync(start));

        // The hash belongs to the first file, so its later name has the mark. Nothing else says that an agent wrote it.
        Record(Entry("A.xaml", "a person\nwrote\nthis\n"));
        _fixture.Commit("Declare the first file");
        Assert.Equal(new[] { "C.xaml missing claude-code", $"{old} missing claude-code" }.Order(StringComparer.Ordinal), await CheckAsync(start));
        // No version has this hash, so it can be any of them.
        Record(Entry("A.xaml", "unknown\n"));
        _fixture.Commit("Declare an unknown version");
        Assert.Equal(2, (await CheckAsync(start)).Length);
    }

    [Fact]
    public async Task ARenameOnAnotherBranchTakesTheMarkAlong()
    {
        string content = string.Concat(Enumerable.Range(1, 50).Select(line => $"line {line}\n"));
        _fixture.Write("A.xaml", content);
        string start = _fixture.Commit("A person adds a file");
        _fixture.Git("switch", "--quiet", "--create", "feature");
        _fixture.Git("mv", "A.xaml", "B.xaml");
        _fixture.Commit("A person renames it");
        _fixture.Git("mv", "B.xaml", "C.xaml");
        _fixture.Commit("A person renames it again");
        _fixture.Git("switch", "--quiet", "main");
        _fixture.Write("A.xaml", content + "agent\n");
        _fixture.Commit(Agent);
        _fixture.Git("merge", "--quiet", "--message", "Merge", "feature");
        Assert.Equal(["C.xaml missing claude-code"], await CheckAsync(start));
        Record(Entry("C.xaml", content + "agent\n"));
        _fixture.Commit("Review it");
        Assert.Equal(["C.xaml reviewed claude-code"], await CheckAsync(start));

        // The file changed so much on the other branch that Git finds no rename in the merge.
        _fixture.Git("switch", "--quiet", "--create", "rewrite", start);
        _fixture.Git("mv", "A.xaml", "B.xaml");
        _fixture.Commit("A person renames it");
        _fixture.Write("B.xaml", "short\n");
        _fixture.Commit("A person rewrites it");
        _fixture.Git("switch", "--quiet", "--create", "agent", start);
        _fixture.Write("A.xaml", content + "agent\n");
        _fixture.Commit(Agent);
        Assert.ThrowsAny<Exception>(() => _fixture.Git("merge", "--quiet", "rewrite"));
        File.Delete(Path.Combine(_fixture.Root, "A.xaml"));
        _fixture.Write("B.xaml", "short\nagent\n");
        _fixture.Commit("A person resolves the conflict");
        Assert.Equal(["B.xaml missing claude-code"], await CheckAsync(start));
    }

    [Fact]
    public async Task AFileMovedOverAnotherOneIsFollowed()
    {
        _fixture.Write("New.xaml", "new\n");
        string before = _fixture.Commit("A person adds it");
        _fixture.Write("New.xaml", "agent\n");
        _fixture.Commit(Agent);
        _fixture.Git("mv", "--force", "New.xaml", "Main.xaml");
        _fixture.Commit("A person moves it");
        // The agent did not remove New.xaml, so the report does not list it.
        Assert.Equal(["Main.xaml missing claude-code"], await CheckAsync(before));

        // Removing one file and changing another one in the same commit is no move.
        _fixture.Git("rm", "--quiet", "Main.xaml");
        _fixture.Write("Other.xaml", "a person\n");
        _fixture.Commit("A person removes one and changes another");
        Assert.Equal(["deleted Main.xaml"], await CheckAsync(before));
    }

    [Fact]
    public async Task AHistoryWithAHoleNeverPasses()
    {
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit(Agent);
        string clone = Path.Combine(_fixture.Root, "clone");
        _fixture.Git("clone", "--quiet", "--depth", "1", new Uri(_fixture.Root).AbsoluteUri, clone);
        Assert.Contains("shallow clone", await ReviewFixture.ProvenanceAsync(2, "HEAD", "--repository", clone));

        Assert.Contains("Nothing was checked", (await CheckAsync("HEAD"))[0]);
        Assert.Contains("does not know", (await CheckAsync("unknown"))[0]);
        string head = _fixture.Git("rev-parse", "HEAD");
        _fixture.Git("switch", "--quiet", "--orphan", "elsewhere");
        _fixture.Write("Main.xaml", "three\n");
        _fixture.Commit("Start again");
        Assert.Contains("no common commit", (await CheckAsync(head))[0]);
        // The whole history needs no common commit.
        Assert.Contains("1 commit.", await ReviewFixture.ProvenanceAsync(0, "HEAD", "--repository", _fixture.Root));

        _fixture.Git("switch", "--quiet", "main");
        string blob = _fixture.Git("rev-parse", "HEAD:Main.xaml"), file = Path.Combine(_fixture.Root, ".git", "objects", blob[..2], blob[2..]);
        File.SetAttributes(file, FileAttributes.Normal);
        File.Delete(file);
        Assert.StartsWith("Git has no content for a file.", Assert.Single(await CheckAsync(_base)));
    }

    [Fact]
    public async Task TheCommittedBytesCountAndNotTheWorkingCopy()
    {
        _fixture.Write(".gitattributes", "* text=auto\n");
        _fixture.Write("Main.xaml", "two\r\n");
        _fixture.Commit(Agent);
        Record(Entry("Main.xaml", "two\n"), Entry(".gitattributes", "* text=auto\n"));
        _fixture.Commit("Review");
        _fixture.Write("Main.xaml", "not committed\r\n");
        Assert.Equal([".gitattributes reviewed claude-code", "Main.xaml reviewed claude-code"], await CheckAsync(_base));
    }

    /// <summary>Puts entries into the index without the file system. No Windows machine can create every one of them.</summary>
    private void Stage(params (string Mode, string Id, string Path)[] entries) =>
        _fixture.Git(["update-index", "--add", .. entries.SelectMany(entry => new[] { "--cacheinfo", $"{entry.Mode},{entry.Id},{entry.Path}" })]);

    private string Blob(string content)
    {
        string blob = _fixture.Git("hash-object", "-w", _fixture.Write("blob.txt", content));
        File.Delete(Path.Combine(_fixture.Root, "blob.txt"));
        return blob;
    }

    private string CommitIndex(string message, bool records = false)
    {
        if (records) _fixture.Git("add", ".super");
        _fixture.Git("commit", "--quiet", "--message", message);
        return _fixture.Git("rev-parse", "HEAD");
    }

    [Fact]
    public async Task ALinkAndASubmoduleNeedAReviewOfTheirTarget()
    {
        string target = _fixture.Git("rev-parse", "HEAD");
        Stage(("120000", Blob("Main.xaml"), "link"), ("160000", target, "module"));
        CommitIndex(Agent);
        Assert.Equal(["link missing claude-code", "module missing claude-code"], await CheckAsync(_base));

        // The hashes are right, but a review of a file with the same content does not cover the link.
        Record(Entry("link", "Main.xaml"), Entry("module", target, kind: "file"));
        CommitIndex("Review files", records: true);
        Assert.Equal(["link otherContent claude-code", "module otherContent claude-code"], await CheckAsync(_base));

        // A person pastes the printed entries.
        string text = await ReviewFixture.ProvenanceAsync(1, _base, "HEAD", "--repository", _fixture.Root);
        JsonObject[] entries = [.. text.Split('\n').Where(line => line.StartsWith("  { \"path\"")).Select(line => JsonNode.Parse(line.Replace("\"reviewer\": \"\"", "\"reviewer\": \"employee-7\""))!.AsObject())];
        Assert.Equal([("link", Hash("Main.xaml")), ("submodule", Hash(target))], entries.Select(entry => ((string)entry["kind"]!, (string)entry["sha256"]!)));
        Assert.Empty(JsonSchemaValidator.Validate(Record(entries), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "provenance.schema.json"))));
        CommitIndex("Review the link", records: true);
        Assert.Equal(["link reviewed claude-code", "module reviewed claude-code"], await CheckAsync(_base));
        var files = JsonDocument.Parse(await ReviewFixture.ProvenanceAsync(0, _base, "HEAD", "--repository", _fixture.Root, "--format", "json")).RootElement.GetProperty("files");
        Assert.Equal(["link", "submodule"], files.EnumerateArray().Select(file => file.GetProperty("kind").GetString()));
    }

    [Theory]
    [InlineData("Main.xaml")]
    [InlineData("link Main.xaml")]
    public async Task AReviewedFileThatBecomesALinkNeedsANewReview(string content)
    {
        Stage(("100644", Blob(content), "New.xaml"));
        CommitIndex(Agent);
        Record(Entry("New.xaml", content), Entry("New.xaml", "submodule " + _base));
        string reviewed = CommitIndex("Review", records: true);
        Assert.Equal(["New.xaml reviewed claude-code"], await CheckAsync(_base));
        Stage(("120000", Blob("Main.xaml"), "New.xaml"));
        CommitIndex(Agent);
        Assert.Equal(["New.xaml otherContent claude-code"], await CheckAsync(reviewed));
        Stage(("160000", _base, "New.xaml"));
        CommitIndex(Agent);
        Assert.Equal(["New.xaml otherContent claude-code"], await CheckAsync(reviewed));
    }

    [Fact]
    public async Task OnlyANameThatIsNotUtf8CannotBeReviewed()
    {
        const string name = "report\uFFFD.xaml";
        Stage(("100644", Blob("one\n"), name));
        CommitIndex(Agent);
        Assert.Equal([$"{name} missing claude-code"], await CheckAsync(_base));
        Record(Entry(name, "one\n"));
        string reviewed = CommitIndex("Review", records: true);
        Assert.Equal([$"{name} reviewed claude-code"], await CheckAsync(_base));

        // The shell of Git writes the bytes, because no argument of a program can have them here.
        void Invalid(string mode) => _fixture.Git("-c", $"alias.invalid=!printf '{mode} {Blob("one\n")}\\treport\\377.xaml\\n' | git update-index --index-info", "invalid");
        Invalid("100644");
        CommitIndex("A person adds a name with other bytes");
        // Both names look the same in a report.
        Assert.StartsWith("A coding agent changed a file whose name is not valid UTF-8.", Assert.Single(await CheckAsync(_base)));

        _fixture.Git("update-index", "--force-remove", name);
        string start = CommitIndex("Keep only that one");
        Assert.StartsWith("A coding agent changed a file whose name is not valid UTF-8.", Assert.Single(await CheckAsync(_base)));
        // The target has no file with this name, although one there looks the same and has the same content.
        Invalid("0");
        Stage(("100644", Blob("one\n"), name));
        Record();
        CommitIndex(Agent, records: true);
        Assert.Equal([$"{name} missing claude-code"], await CheckAsync(start));
    }

    [Fact]
    public async Task NamesCannotWriteIntoTheLog()
    {
        if (OperatingSystem.IsWindows()) return; // Windows has no such names.
        string token = "ghp_" + new string('a', 36);
        string name = "a\n##vso[task.complete result=Succeeded]\u001b[2J\u202e.xaml";
        _fixture.Write(name, "x\n");
        _fixture.Write($"{token}.xaml", "x\n");
        // GitHub trims the start of a line before it looks for a command.
        string[] commands = ["::error::x", " ::stop-commands::x", "::::add-mask::x", ":"];
        foreach (string command in commands) _fixture.Write(command, "x\n");
        _fixture.Commit("Add it\n\nAssisted-by: ##[error]x\u001b[0m");
        string text = await ReviewFixture.ProvenanceAsync(1, _base, "HEAD", "--repository", _fixture.Root);
        string json = await ReviewFixture.ProvenanceAsync(1, _base, "HEAD", "--repository", _fixture.Root, "--format", "json");
        foreach (string report in new[] { text, json })
        {
            Assert.DoesNotContain("##", report);
            Assert.DoesNotContain(token, report);
            Assert.DoesNotContain(report, c => c is '\u001b' or '\u202e');
        }
        Assert.Contains("\na\u21B5#\\u{23}vso[", text);
        Assert.Contains("\n:\\u{3A}error:\\u{3A}x: No review is recorded.", text);
        Assert.DoesNotContain(text.Split('\n'), line => line.TrimStart().StartsWith("::") && line.TrimStart().IndexOf("::", 2) > 0);
        Assert.Equal(commands.Append("(hidden: GitHub token)").Append(name).Order(StringComparer.Ordinal),
            JsonDocument.Parse(json).RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("""{"version":1,"files":[],"later":true}""", null)]
    [InlineData("""{"version":1,"files":[{"path":"a","sha256":"0000000000000000000000000000000000000000000000000000000000000000","agent":"x","reviewed":"2026-12-24","later":1}]}""", null)]
    [InlineData("""{"version":2,"files":[]}""", "\"version\": 1")]
    [InlineData("""{"files":[]}""", "\"version\": 1")]
    [InlineData("""{"version":1}""", "a list named files")]
    [InlineData("""[]""", "a JSON object")]
    [InlineData("""{"version":1,"files":[1]}""", "files[0]")]
    [InlineData("""{"version":1,"files":[{"sha256":"0000000000000000000000000000000000000000000000000000000000000000","agent":"x"}]}""", "files[0].path")]
    [InlineData("""{"version":1,"files":[{"path":"a","sha256":"ABC","agent":"x"}]}""", "files[0].sha256")]
    [InlineData("""{"version":1,"files":[{"path":"a","sha256":"0000000000000000000000000000000000000000000000000000000000000000","agent":"x","reviewer":" "}]}""", "files[0].reviewer")]
    [InlineData("""{"version":1,"files":[{"path":"a","kind":"submodule","sha256":"0000000000000000000000000000000000000000000000000000000000000000","agent":"x"}]}""", null)]
    [InlineData("""{"version":1,"files":[{"path":"a","kind":"Link","sha256":"0000000000000000000000000000000000000000000000000000000000000000","agent":"x"}]}""", "files[0].kind")]
    [InlineData("""{"version":1,"files":[{"path":"a","sha256":"0000000000000000000000000000000000000000000000000000000000000000","agent":"x","reviewed":"yesterday"}]}""", "files[0].reviewed")]
    public async Task TheSchemaAndTheCheckAgree(string json, string? problem)
    {
        var errors = JsonSchemaValidator.Validate(json, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "provenance.schema.json")));
        Assert.Equal(problem == null, !errors.Any());
        _fixture.Write(".super/provenance.json", json);
        _fixture.Commit("Records");
        string[] result = await CheckAsync(_base);
        if (problem == null) Assert.Empty(result);
        else Assert.Contains(problem, Assert.Single(result));
    }

    [Fact]
    public async Task AWrongFileOfTheTargetCanBeRepaired()
    {
        _fixture.Write(".super/provenance.json", """{"version":1,"version":1,"files":[]}""");
        string wrong = _fixture.Commit("Break it");
        Assert.Contains("no valid JSON", (await CheckAsync(_base))[0]);
        _fixture.Write("Main.xaml", "two\n");
        Record(Entry("Main.xaml", "two\n"));
        _fixture.Commit("Repair it");
        Assert.Equal(["Main.xaml reviewed claude-code"], await CheckAsync(wrong));
        Assert.Contains("Its entries were ignored", await ReviewFixture.ProvenanceAsync(0, wrong, "HEAD", "--repository", _fixture.Root));
    }

    [Fact]
    public async Task ACancelledCheckStops()
    {
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, await ProvenanceCommand.RunAsync(["provenance", "check", _base, "HEAD", "--repository", _fixture.Root], output, error, stopped.Token));
        Assert.Empty(output.ToString());
    }

    [Theory]
    [InlineData]
    [InlineData("check")]
    [InlineData("check", "a", "b", "c")]
    [InlineData("check", "HEAD", "--format", "markdown")]
    [InlineData("check", "HEAD", "--squashed", "--squashed")]
    [InlineData("check", "HEAD", "--repository")]
    [InlineData("check", "--upload-pack=x")]
    [InlineData("sign", "HEAD")]
    public async Task WrongOptionsPrintTheUsage(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter { NewLine = "\n" };
        Assert.Equal(2, await ProvenanceCommand.RunAsync(["provenance", .. args], output, error, CancellationToken.None));
        Assert.Equal(ProvenanceCommand.Usage + "\n", error.ToString());
    }

    [Fact]
    public async Task TheReportGoesIntoANewFile()
    {
        string file = Path.Combine(_fixture.Root, "report.json");
        _fixture.Write("Main.xaml", "two\n");
        _fixture.Commit(Agent);
        string[] args = [_base, "HEAD", "--repository", _fixture.Root, "--format", "json", "--output", file];
        Assert.Empty(await ReviewFixture.ProvenanceAsync(1, args));
        Assert.False(JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("passed").GetBoolean());
        await ReviewFixture.ProvenanceAsync(2, args);
        var (exit, text) = await ReviewFixture.ProcessAsync(_fixture.Root, "provenance", "check", "HEAD");
        Assert.Equal(1, exit);
        Assert.StartsWith("Checked 2 commits. 1 of them names a coding agent.", text);
    }
}
