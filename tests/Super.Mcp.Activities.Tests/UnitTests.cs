using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Shared;
using Xunit;

namespace Super.Mcp.Activities.Tests;

public sealed class UnitTests
{
    [Fact]
    public void ArgumentsBecomeJson()
    {
        var day = new DateTime(2026, 12, 24, 8, 30, 0, DateTimeKind.Utc);
        var json = McpArguments.Read("Call", null, new Dictionary<string, object>
        {
            ["text"] = "a", ["none"] = null!, ["flag"] = true, ["whole"] = 9007199254740993L, ["money"] = 12.50m, ["ratio"] = 0.1, ["day"] = day,
            ["id"] = Guid.Empty, ["list"] = new object[] { 1, "b", new[] { 2, 3 } }, ["map"] = new Hashtable { ["x"] = 1 },
            ["more"] = new Dictionary<string, object> { ["y"] = 2 }, ["node"] = new JsonArray(4), ["element"] = JsonDocument.Parse("[5]").RootElement
        });
        Assert.Equal("""{"text":"a","none":null,"flag":true,"whole":9007199254740993,"money":12.50,"ratio":0.1,"day":"2026-12-24T08:30:00.0000000Z","id":"00000000-0000-0000-0000-000000000000","list":[1,"b",[2,3]],"map":{"x":1},"more":{"y":2},"node":[4],"element":[5]}""", json.ToJsonString());
    }

    [Fact]
    public void TheTextForAHashKeepsLettersAsTheGuideSays() => Assert.Equal("""{"a":"Grüße <b> & '+'","b":"\uD83D\uDE00"}""",
        McpArguments.Text(McpArguments.Read("Call", """{ "a": "Grüße <b> & '+'", "b": "😀" }""", null)));

    [Fact]
    public void AValueThatIsNoJsonIsAMistake()
    {
        JsonElement closed;
        using (var document = JsonDocument.Parse("[1]")) closed = document.RootElement;
        foreach (var value in new[] { default, closed })
            Assert.Contains("no valid JSON", Assert.Throws<McpException>(() => McpArguments.Read("Call", null, new Dictionary<string, object> { ["a"] = value })).Message);
    }

    [Fact]
    public void MissingArgumentsAreAnEmptyObject() => Assert.Equal("{}", McpArguments.Read("Call", " ", null).ToJsonString());

    [Theory, InlineData("[1]"), InlineData("text"), InlineData("null"), InlineData("""{"a":1,"a":2}"""), InlineData("""{"b":[{"a":1,"a":2}]}""")]
    public void OnlyOneObjectWithUniqueNamesIsAccepted(string json)
    {
        var error = Assert.Throws<McpException>(() => McpArguments.Read("Call", json, null));
        Assert.DoesNotContain("\"", error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void ValuesWithoutAClearMeaningAreAMistake()
    {
        var loop = new Dictionary<string, object>();
        loop["self"] = loop;
        Assert.Contains("nested", Assert.Throws<McpException>(() => McpArguments.Read("Call", null, loop)).Message);
        foreach (var value in new object[] { new StringBuilder(), double.NaN, new Hashtable { [1] = 2 } })
            Assert.Contains("'value'", Assert.Throws<McpException>(() => McpArguments.Read("Call", null, new Dictionary<string, object> { ["value"] = value })).Message);
        Assert.Contains("not both", Assert.Throws<McpException>(() => McpArguments.Read("Call", "{}", loop)).Message);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a b", "a b")]
    [InlineData("", "=?base64??=")]
    [InlineData(" a", "=?base64?IGE=?=")]
    [InlineData("a\r\nb", "=?base64?YQ0KYg==?=")]
    [InlineData("=?base64?YQ==?=", "=?base64?PT9iYXNlNjQ/WVE9PT89?=")]
    public void AHeaderValueIsSafe(string value, string expected) => Assert.Equal(expected, HttpHeaders.Encode(value));

    [Theory]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"A"},"b":{"type":"object","properties":{"c":{"type":"integer","x-mcp-header":"C"}}}}}""", 2)]
    [InlineData("""{"type":"object","properties":{"x-mcp-header":{"type":"object"}}}""", 0)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","enum":["x-mcp-header"],"default":{"x-mcp-header":1}}}}""", 0)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"A"},"b":{"type":"string","x-mcp-header":"a"}}}""", -1)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"A B"}}}""", -1)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"number","x-mcp-header":"A"}}}""", -1)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"array","items":{"type":"string","x-mcp-header":"A"}}}}""", -1)]
    [InlineData("""{"type":"object","x-mcp-header":"A"}""", -1)]
    public void HeaderRulesFollowTheSpecification(string schema, int count) =>
        Assert.Equal(count, HttpHeaders.Read(JsonDocument.Parse($"{{\"inputSchema\":{schema}}}").RootElement)?.Count ?? -1);

    [Fact]
    public async Task LinesHaveALimit()
    {
        var reader = new LineReader(new Slow("one\r\n\nthree\nlast"), 10);
        var lines = new List<string>();
        while (await reader.ReadAsync(default) is { } line) lines.Add(Encoding.UTF8.GetString(line.Span));
        Assert.Equal(["one", "", "three", "last"], lines);
        await Assert.ThrowsAsync<LineTooLongException>(async () => await new LineReader(new Slow(new string('x', 20_000)), 10_000).ReadAsync(default));
        await Assert.ThrowsAsync<LineTooLongException>(async () => await new LineReader(new Slow("12345678901\n"), 10).ReadAsync(default));
    }

    [Fact]
    public void PathHasOnlyFullFolders()
    {
        string first = Path.GetTempPath(), second = AppContext.BaseDirectory;
        var path = string.Join(Path.PathSeparator, first, "", ".", "bin", second);
        Assert.Equal([first, second], ProgramPath.Folders(path));
        var environment = ChildEnvironment.Create([new("MODE", "a")], name => name switch { "PATH" => path, "SECRET" => "b", "HOME" or "SystemRoot" => "c", _ => null });
        Assert.Equal(string.Join(Path.PathSeparator, first, second), environment["PATH"]);
        Assert.Equal(("a", "c"), (environment["MODE"], environment[OperatingSystem.IsWindows() ? "SystemRoot" : "HOME"]));
        Assert.False(environment.ContainsKey("SECRET"));
        foreach (var name in new[] { "", "A=B", "A\0" })
            Assert.Throws<ArgumentException>(() => ChildEnvironment.Create([new(name, "a")]));
    }

    [Fact]
    public void AProgramComesFromPathOrAFullPath()
    {
        var folder = Directory.CreateTempSubdirectory("super-path-");
        try
        {
            string name = OperatingSystem.IsWindows() ? "tool.cmd" : "tool", file = Path.Combine(folder.FullName, name);
            File.WriteAllText(file, "");
            if (!OperatingSystem.IsWindows())
            {
                Assert.Null(ProgramPath.Find("tool", folder.FullName));
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            Assert.Equal(file, ProgramPath.Find("tool", folder.FullName), ignoreCase: true);
            Assert.Equal(file, ProgramPath.Find(file, ""), ignoreCase: true);
            Assert.Null(ProgramPath.Find("other", folder.FullName));
            foreach (var wrong in new[] { "", ".", "..", "./tool", "sub/tool", "sub\\tool", "C:tool", "tool\n" }) Assert.Null(ProgramPath.Find(wrong, folder.FullName));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task AnArgumentCannotBecomeACommandOfCmd()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".cmd");
        File.WriteAllText(file, "@echo off\r\n");
        try
        {
            var environment = ChildEnvironment.Create([]);
            foreach (var argument in new[] { "a&calc", "%PATH%", "a\"b", "a|b", "a\nb" })
                Assert.Throws<ProgramStartException>(() => ChildProcess.Start(file, [argument], environment));
            var process = ChildProcess.Start(file, ["-y", "server@1.2.3", "C:\\Program Files\\data"], environment);
            Assert.Equal(0, await process.Exited.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally { File.Delete(file); }
    }

    /// <summary>Returns a few bytes at a time, as a pipe does.</summary>
    private sealed class Slow(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellation);
    }
}
