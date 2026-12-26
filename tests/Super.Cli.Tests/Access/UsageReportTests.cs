using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Corvus.Text.Json.RuntimeEvaluator;
using Super.Cli.Access;
using Xunit;

namespace Super.Cli.Tests.Access;

public sealed class UsageReportTests : IDisposable
{
    private const string Prefix = "io.github.marius_bughiu.super.";
    private const string Password = "Pa55word-synthetic";
    private static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "access-report");
    private readonly string _folder = Directory.CreateTempSubdirectory("super-access-").FullName;
    private int _reports;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Save(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Event(string kind = "asset.read", string time = "2026-03-10T08:00:00.0000000Z", string? process = "Orders",
        string? user = "robot-a", string? folder = "Shared", string? asset = null, params (string Key, string Value)[] more)
    {
        var fields = new Dictionary<string, string> { [Prefix + "security.time"] = time, [Prefix + "security.event"] = kind, [Prefix + "security.version"] = "1.2.0" };
        if (process != null) fields["service.name"] = process;
        if (user != null) fields["user.name"] = user;
        if (folder != null) fields[Prefix + "folder.name"] = folder;
        if (asset != null) fields[Prefix + "activity.argument.AssetName"] = asset;
        foreach (var (key, value) in more) fields[key] = value;
        return JsonSerializer.Serialize(fields);
    }

    private static string GrantsFile(params string[] folders) =>
        $$"""{"type":"{{Prefix}}access.grants","schemaVersion":"1.0.0","collected":"2026-03-31T10:00:00Z","folders":[{{string.Join(",", folders)}}]}""";

    private static string Folder(string path, string assets = "", string unread = "", string account = "robot-a", string type = "DirectoryRobot") => $$"""
        {"path":"{{path}}","unread":[{{unread}}],"accounts":[{"name":"{{account}}","type":"{{type}}","roles":["Automation User"]}],"assets":[{{assets}}]}
        """;

    private sealed record Result(int Code, string Output, string Error, string Folder)
    {
        internal string Text(string file) => File.ReadAllText(Path.Combine(Folder, file));
        internal JsonElement Json(string file = "report.json") => JsonDocument.Parse(Text(file)).RootElement;
        internal string[] Statuses() => Json().GetProperty("grants").GetProperty("entitlements").EnumerateArray()
            .Select(item => $"{item.GetProperty("folder").GetString()} {item.GetProperty("name").GetString()} {item.GetProperty("status").GetString()}").ToArray();
        internal string[] Targets() => Json().GetProperty("integrations").EnumerateArray()
            .Select(item => $"{item.GetProperty("kind").GetString()} {item.GetProperty("target").GetString()} {item.GetProperty("count").GetInt64()}").ToArray();
        // The targets and the events without one of the first process.
        internal string[] Inventory()
        {
            var process = Json("observed-inventory.json").GetProperty("processes")[0];
            return [.. process.GetProperty("targets").EnumerateArray().Select(item => $"{item.GetProperty("kind")} {item.GetProperty("folder")} {item.GetProperty("name")} {item.GetProperty("count")}"),
                .. process.GetProperty("withoutTarget").EnumerateArray().Select(item => $"{item.GetProperty("event")} {item.GetProperty("count")}")];
        }
        internal long Input(string name) => Json().GetProperty("input").GetProperty(name).GetInt64();
    }

    private async Task<Result> Report(IEnumerable<string> arguments, CancellationToken token = default)
    {
        string target = Path.Combine(_folder, $"report-{_reports++}");
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AccessCommand.RunAsync(["access", "usage-report", .. arguments, "--output", target], output, error, token);
        return new(code, output.ToString(), error.ToString(), target);
    }

    private Task<Result> March(string events, string? grants = null, string? mapping = null, string name = "events.jsonl")
    {
        var arguments = new List<string> { Save(name, events), "--as-of", "2026-03-31", "--days", "31" };
        if (grants != null) arguments.AddRange(["--grants", Save("grants.json", grants)]);
        if (mapping != null) arguments.AddRange(["--mapping", Save("mapping.json", mapping)]);
        return Report(arguments);
    }

    private static JsonSchemaEvaluator Schema(string folder, string name) => JsonSchemaEvaluator.Compile(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, folder, name)), new JsonSchemaEvaluatorOptions
        {
            DefaultDialect = JsonSchemaDialect.Draft202012, CodeGeneration = JsonSchemaCodeGeneration.Disabled, CompileRegularExpressions = false,
            DocumentResolver = null, FallbackDocumentResolver = null, AssertFormat = true
        });

    [Fact]
    public async Task TheSampleGivesTheSameBytesEveryTime()
    {
        string[] arguments = [Path.Combine(Sample, "events.jsonl"), "--grants", Path.Combine(Sample, "grants.json"),
            "--mapping", Path.Combine(Sample, "mapping.json"), "--as-of", "2026-03-31"];
        var result = await Report(arguments);
        Assert.Equal((1, ""), (result.Code, result.Error));
        Assert.Contains("90 days. 119 events of 3 processes", result.Output);
        var expected = Directory.GetFiles(Path.Combine(Sample, "expected")).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(expected, Directory.GetFiles(result.Folder).Select(Path.GetFileName).Order());
        foreach (string? name in expected)
            Assert.Equal(File.ReadAllText(Path.Combine(Sample, "expected", name!)), result.Text(name!));

        // The order of the events in the files does not matter.
        var lines = File.ReadAllLines(arguments[0]);
        Directory.CreateDirectory(Path.Combine(_folder, "split"));
        Save("split/b.jsonl", string.Join('\n', lines[..40].Reverse()));
        Save("split/a.jsonl", string.Join('\n', lines[40..]));
        arguments[0] = Path.Combine(_folder, "split");
        var again = await Report(arguments);
        foreach (string? name in expected) Assert.Equal(result.Text(name!), again.Text(name!));
    }

    [Fact]
    public void ThePublishedSchemasDescribeTheFiles()
    {
        using var inventory = Schema("access-schemas", "observed-inventory-1.0.0.schema.json");
        string file = File.ReadAllText(Path.Combine(Sample, "expected", "observed-inventory.json"));
        Assert.True(inventory.Evaluate(file));
        foreach (var (part, value) in new[] { ("\"schemaVersion\": \"1.0.0\"", "\"schemaVersion\": \"2.0.0\""), ("\"count\": 23", "\"count\": 0"), ("\"kind\": \"host\"", "\"kind\": \"A host\"") })
            Assert.False(inventory.Evaluate(file.Replace(part, value)), part);
        using var grants = Schema("access-schemas", "grants-1.0.0.schema.json");
        string granted = File.ReadAllText(Path.Combine(Sample, "grants.json"));
        Assert.True(grants.Evaluate(granted));
        Assert.False(grants.Evaluate(granted.Replace("\"unread\"", "\"other\"")));

        // The sample events are records of the published envelope.
        var versions = new[] { "1.0.0", "1.1.0", "1.2.0" }.ToDictionary(version => version, version => Schema("guard", version + ".schema.json"));
        foreach (string line in File.ReadLines(Path.Combine(Sample, "events.jsonl")))
            Assert.True(versions[JsonNode.Parse(line)![Prefix + "security.version"]!.GetValue<string>()].Evaluate(line), line);
        foreach (var schema in versions.Values) schema.Dispose();
    }

    [Fact]
    public async Task ExportsOfAzureAndSplunkGiveTheReportOfTheOriginalFile()
    {
        string[] lines = [Event(asset: "Limit"), Event("credential.read", asset: "Portal, \"new\""),
            Event("ai.call", more: [(Prefix + "ai.server", "ai.example.com"), ("unknown.field", "later")])];
        var expected = await March(string.Join('\n', lines));
        Assert.Equal(0, expected.Code);
        static string Cell(string text) => $"\"{text.Replace("\"", "\"\"")}\"";
        string Row(string line, bool time) => (time ? "2026-03-10 08:00:01," : "") + Cell(line);

        var exports = new Dictionary<string, string>
        {
            ["portal.csv"] = "\uFEFFTimeGenerated,RawData\r\n" + string.Join("\r\n", lines.Select(line => Row(line, true))),
            ["query.json"] = JsonSerializer.Serialize(new { tables = new[] { new { name = "PrimaryResult",
                columns = new[] { new { name = "TimeGenerated", type = "datetime" }, new { name = "RawData", type = "string" } },
                rows = lines.Select(line => new[] { "2026-03-10T08:00:01Z", line }) } } }, new JsonSerializerOptions { WriteIndented = true }),
            ["cli.json"] = JsonSerializer.Serialize(lines.Select(line => new { RawData = line, TableName = "PrimaryResult" })),
            ["splunk.csv"] = "\"_time\",\"_raw\"\n" + string.Join('\n', lines.Select(line => Row(line, true))) + "\n",
            ["splunk.json"] = string.Join('\n', lines.Select((line, i) => JsonSerializer.Serialize(new { preview = false, offset = i, result = new { _raw = line } }))
                .Prepend("""{"preview":true,"offset":0,"result":{"_raw":"{}"}}""").Append("""{"preview":false,"lastrow":true}""").Append("""{"messages":[{"type":"INFO","text":"done"}]}""")),
            ["results.json"] = JsonSerializer.Serialize(new { preview = false, init_offset = 0, messages = Array.Empty<string>(), results = lines.Select(line => new { _raw = line }) })
        };
        foreach (var (name, text) in exports)
        {
            var result = await March(text, name: name);
            Assert.True(result.Code == 0, name + result.Error + result.Output);
            Assert.Equal(expected.Text("report.json"), result.Text("report.json"));
        }
        Assert.Equal(["ai ai.example.com 1", "asset Limit 1", "credential Portal, \"new\" 1", "folder Shared 3"], expected.Targets());
    }

    [Fact]
    public async Task ColumnsCanHaveTheNamesOfTheEnvelopeOfSplunkOrOfTheMapping()
    {
        // The multi-value field is how Splunk shows a field that an index and a search both extract.
        var splunk = await March("""{"preview":false,"offset":0,"result":{"_time":"2026-03-10T08:00:00.000+00:00","event_name":["credential.read","credential.read"],"app":"Orders","user":"robot-a","activity.argument.AssetName":"Portal"}}""");
        Assert.Equal(["credential Portal 1"], splunk.Targets());
        var table = await March("Zeit,Ereignis,Prozess,Adresse,Other\n2026-03-10T09:00:00+01:00,http.request,Orders,https://api.example.com/a?b=c,x\n",
            mapping: """{"columns":{"Zeit":"security.time","Ereignis":"security.event","Prozess":"service.name","Adresse":"activity.argument.RequestUrl"}}""", name: "table.csv");
        Assert.Equal(["host api.example.com 1"], table.Targets());
        Assert.Equal("2026-03-10T08:00:00.0000000Z", table.Json().GetProperty("integrations")[0].GetProperty("firstSeen").GetString());
        var unknown = await March("Zeit,Ereignis\n1,2\n", name: "table.csv");
        Assert.Equal(2, unknown.Code);
        Assert.Contains("table.csv: No column", unknown.Error);
        Assert.Contains("--mapping", unknown.Error);
    }

    [Fact]
    public async Task UnreadableLinesAreCountedAndNeverShown()
    {
        string[] lines = [Event(asset: "Limit"), "{\"broken\": \"" + Password, "[]", Event(time: "2026-03-10T08:00:00"), Event(more: [(Prefix + "security.version", "2.0.0")]),
            "{\"a\":\"" + new string('x', LineReader.MaxLine) + "\"}", "", Event(asset: "Limit")];
        var result = await March(string.Join("\r\n", lines), GrantsFile(Folder("Shared", """{"name":"Limit"},{"name":"Other"}""")));
        // Other could be in one of the broken lines.
        Assert.Equal(3, result.Code);
        Assert.Equal((2, 5), (result.Input("events"), result.Input("unreadable")));
        Assert.Contains("5 lines or rows hold no readable event", result.Output);
        Assert.False(result.Json().GetProperty("complete").GetBoolean());
        Assert.DoesNotContain(Password, result.Output + result.Error + result.Text("report.json"));
    }

    [Theory]
    [InlineData("""{"tables":[{"name":"PrimaryResult","columns":[{"name":"RawData","type":"string"}],"rows":[["EVENT"]]}],"error":{"code":"PartialError","message":"SECRET"}}""")]
    [InlineData("""{"error":{"code":"PartialError","message":"SECRET"},"tables":[{"name":"PrimaryResult","columns":[{"name":"RawData","type":"string"}],"rows":[["EVENT"]]}]}""")]
    [InlineData("""{"tables":[{"name":"PrimaryResult","columns":[{"name":"RawData","type":"string"}],"rows":[["EVENT"]]},{"name":"Second","columns":[{"name":"RawData","type":"string"}],"rows":[["SECRET"]]}]}""")]
    [InlineData("""{"preview":false,"offset":0,"result":{"_raw":"EVENT"}}LINE{"messages":[{"type":"ERROR","text":"SECRET"}]}""")]
    [InlineData("""{"preview":false,"init_offset":0,"messages":[{"type":"WARN","text":"SECRET"}],"results":[{"_raw":"EVENT"}]}""")]
    public async Task APartialQueryResultMakesTheReportIncomplete(string text)
    {
        var result = await March(text.Replace("EVENT", JsonEncodedText.Encode(Event(asset: "Limit")).ToString()).Replace("LINE", "\n"));
        Assert.Equal(3, result.Code);
        Assert.Equal((1, 1), (result.Input("events"), result.Input("partialFiles")));
        Assert.DoesNotContain("SECRET", result.Output + result.Text("report.json"));
    }

    [Theory]
    [InlineData("events.csv", "RawData\n\"QUOTED\"\n", 2)]
    [InlineData("events.json", "[EVENT]", 2)]
    [InlineData("events.jsonl", "EVENT\nOTHER", 3)]
    public async Task ADamagedCharacterMakesNoOtherName(string file, string text, int code)
    {
        // As Latin-1 this sign is one byte that cannot stand alone in UTF-8.
        string damaged = Event(asset: "Limit0").Replace("Limit0", "Limit§");
        string path = Path.Combine(_folder, file);
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(text.Replace("EVENT", damaged).Replace("QUOTED", damaged.Replace("\"", "\"\"")).Replace("OTHER", Event())));
        var result = await Report([path, "--as-of", "2026-03-31", "--days", "31"]);
        Assert.Equal(code, result.Code);
        if (code == 2) Assert.Contains("is not valid UTF-8", result.Error);
        else Assert.Equal((1, 1), (result.Input("events"), result.Input("unreadable")));
    }

    [Theory]
    [InlineData("""{"results":[ROW],"preview":false,"init_offset":0,"messages":[]}""")]
    [InlineData("""{"preview":false,"messages":[],"init_offset":0,"results":[ROW]}""")]
    [InlineData("""{"messages":[],"highlighted":{"results":1},"results":[ROW],"preview":false}""")]
    // Far behind the start of the file, and behind a value that is longer than one read.
    [InlineData("""{"preview":false,"fields":[FIELDS],"messages":[{"type":"INFO","text":"LONG"}],"init_offset":0,"results":[ROW]}""")]
    [InlineData("""{"LONG":1,"results":[ROW]}""")]
    [InlineData("""{"statistics":{"query":"LONG"},"tables":[{"columns":[{"name":"RawData","type":"string"}],"rows":[RAW]}]}""")]
    public async Task ADocumentIsFoundByItsFieldsInAnyOrder(string text)
    {
        string raw = JsonSerializer.Serialize(Event(asset: "Limit"));
        text = text.Replace("ROW", $$"""{"_raw":{{raw}}}""").Replace("RAW", $"[{raw}]").Replace("LONG", new string('x', 200_000))
            .Replace("FIELDS", string.Join(',', Enumerable.Repeat("""{"name":"results"}""", 5000)));
        // Without the document the other file would make a complete report that calls Limit unused.
        string other = Save("other.jsonl", Event("http.request"));
        string grants = Save("grants.json", GrantsFile(Folder("Shared", """{"name":"Limit"}""")));
        foreach (string layout in new[] { text, text.Replace("],\"", "],\n  \""), "\uFEFF\n" + text })
        {
            var result = await Report([Save("results.json", layout), other, "--grants", grants, "--as-of", "2026-03-31", "--days", "31"]);
            Assert.Equal((0, ""), (result.Code, result.Error));
            Assert.Equal((2, 0), (result.Input("events"), result.Input("unreadable")));
            Assert.Contains("Shared Limit used", result.Statuses());
        }
    }

    [Theory]
    // Other formats of Splunk hold the events too.
    [InlineData("""{"preview":false,"messages":[],"init_offset":0,"fields":["_raw"],"rows":[["EVENT"]]}""", 2)]
    [InlineData("""{"messages":[],"preview":false,"init_offset":0,"fields":["_raw"],"columns":[["EVENT"]]}""", 2)]
    [InlineData("""{"preview":false,"offset":0,"row":{"_raw":"EVENT"}}""", 3)]
    [InlineData("""{"messages":[],"rows":[["EVENT"]]}""", 3)]
    // Two answers in one file.
    [InlineData("LINE\n{\"results\":[{\"_raw\":\"EVENT\"}],\"messages\":[],\"preview\":false}", 3)]
    [InlineData("LINE\n{\"error\":{\"code\":\"BadArgument\"}}", 3)]
    // The download stopped.
    [InlineData("""{"messages":[],"results":[{"_raw":"EVENT"}""", 2)]
    [InlineData("""{"messages":[],"preview":false,"init_off""", 3)]
    public async Task AJsonFileThatIsNotUnderstoodIsNeverSkipped(string text, int code)
    {
        string file = Save("results.json", text.Replace("EVENT", JsonEncodedText.Encode(Event(asset: "Limit")).ToString()).Replace("LINE", Event()));
        var result = await Report([file, Save("other.jsonl", Event("http.request")), "--as-of", "2026-03-31", "--days", "31"]);
        Assert.True(code == result.Code, result.Output + result.Error);
        if (code == 3) Assert.Equal(1, result.Input("unreadable"));
    }

    [Fact]
    public async Task APreviewOfASearchIsNoResult()
    {
        static string Document(bool preview, params string[] lines) =>
            JsonSerializer.Serialize(new { preview, init_offset = 0, results = lines.Select(line => new { _raw = line }) });
        static string Line(bool preview, string line) => JsonSerializer.Serialize(new { preview, offset = 0, result = new { _raw = line } });
        const string end = """{"preview":false,"lastrow":true}""";
        string grants = Save("grants.json", GrantsFile(Folder("Shared", """{"name":"Limit"},{"name":"Rate"}""")));
        string used = Event(asset: "Limit"), provisional = Event(asset: "Rate");
        Task<Result> Both(string first) =>
            Report([Save("first.json", first), Save("final.json", Document(false, used)), "--grants", grants, "--as-of", "2026-03-31", "--days", "31"]);

        // The complete result of the same search can be missing, so nothing else in the report is certain.
        foreach (string preview in new[] { Document(true, used, provisional), Line(true, used) + "\n" + Line(true, provisional), Line(false, "{}").Replace("false", "true") })
        {
            var result = await Both(preview);
            Assert.Equal((3, ""), (result.Code, result.Error));
            Assert.Equal((1, 1, 0), (result.Input("events"), result.Input("partialFiles"), result.Input("unreadable")));
            Assert.DoesNotContain("Shared Rate used", result.Statuses());
            Assert.Contains("only a preview", result.Output);
        }

        // An export sends the previews before the result. A search without a result ends with a line that has no event.
        var final = await Both(Line(true, provisional) + "\n" + Line(false, provisional) + "\n" + end);
        Assert.Equal((0, 2, 0), (final.Code, final.Input("events"), final.Input("partialFiles")));
        var none = await Both(Line(true, provisional) + "\n" + end);
        Assert.Equal((1, 1, 0), (none.Code, none.Input("events"), none.Input("partialFiles")));

        // The result does not repeat a problem of its preview.
        const string problem = """{"preview":true,"offset":0,"messages":[{"type":"TYPE","text":"SECRET"}],"result":{}}""";
        foreach (var (type, code) in new[] { ("INFO", 1), ("WARN", 3), ("ERROR", 3) })
        {
            var result = await Both(problem.Replace("TYPE", type) + "\n" + Line(false, provisional) + "\n" + end);
            Assert.Equal((code == 3 ? 3 : 0, code == 3 ? 1 : 0), (result.Code, result.Input("partialFiles")));
            var noEvent = await Both(problem.Replace("TYPE", type) + "\n" + end);
            Assert.Equal((code, code == 3 ? 1 : 0), (noEvent.Code, noEvent.Input("partialFiles")));
            Assert.DoesNotContain("SECRET", noEvent.Output + noEvent.Text("report.json"));
        }

        var alone = await March(Document(true, used));
        Assert.Equal(2, alone.Code);
        Assert.Contains("1 files can lack results", alone.Error);
    }

    [Fact]
    public async Task DifferentValuesOfOneFieldMakeTheRowUnreadable()
    {
        string grants = GrantsFile(Folder("Shared", """{"name":"Limit"},{"name":"Other"}"""));
        const string row = """{"preview":false,"result":{"security.time":"2026-03-10T08:00:00Z","event_name":EVENT,"app":"Orders","user":USER,"folder.name":"Shared","activity.argument.AssetName":ASSET}}""";
        Task<Result> Splunk(string asset, string user = "\"robot-a\"", string kind = "\"asset.read\"") =>
            March(Event("http.request") + "\n" + row.Replace("EVENT", kind).Replace("USER", user).Replace("ASSET", asset), grants);

        var same = await Splunk("""["Limit","Limit"]""", """["robot-a","robot-a"]""", """["asset.read","asset.read"]""");
        Assert.Equal((1, 0), (same.Code, same.Input("unreadable")));
        Assert.Contains("Shared Limit used", same.Statuses());
        // Each report uses the same files, so only one runs at a time.
        foreach (var run in new[] { () => Splunk("""["Limit","Other"]"""), () => Splunk("""["Limit",null]"""), () => Splunk("\"Limit\"", """["robot-a","robot-b"]"""),
            () => Splunk("\"Limit\"", kind: """["asset.read","http.request"]""") })
        {
            var result = await run();
            Assert.Equal((3, 1, 1), (result.Code, result.Input("events"), result.Input("unreadable")));
        }

        // Splunk writes the values of a list on separate lines of a CSV cell.
        Task<Result> Table(string asset, string more = "") => March("security.time,security.event,user.name,folder.name,activity.argument.AssetName,"
            + "activity.argument.FolderPath,io.github.marius_bughiu.super.activity.argument.AssetName\n2026-03-10T08:00:00Z,asset.read,robot-a,Shared," + asset + ",Shared," + more + "\n"
            + "2026-03-10T08:00:00Z,http.request,robot-a,Shared,,,\n", grants, name: "table.csv");
        foreach (var run in new[] { () => Table("\"Limit\nLimit\""), () => Table("\"Limit\r\nLimit\r\n\""), () => Table("Limit", "Limit") })
        {
            var result = await run();
            Assert.Equal((1, 0), (result.Code, result.Input("unreadable")));
            Assert.Contains("Shared Limit used", result.Statuses());
        }
        // Two columns can stand for the same field.
        foreach (var run in new[] { () => Table("\"Limit\nOther\""), () => Table("Limit", "Other") })
        {
            var result = await run();
            Assert.Equal((3, 1, 1), (result.Code, result.Input("events"), result.Input("unreadable")));
        }

        // The original record is one answer, whatever the columns next to it say.
        string raw = JsonSerializer.Serialize(Event(asset: "Limit"));
        var original = await March($$$"""{"result":{"activity.argument.AssetName":["Limit","Other"],"_raw":{{{raw}}}}}""", grants);
        Assert.Equal((1, 0), (original.Code, original.Input("unreadable")));
        Assert.Contains("Shared Limit used", original.Statuses());
        Assert.Equal(3, (await March(Event("http.request") + "\n" + $$$"""{"result":{"_raw":[{{{raw}}},"{}"]}}""", grants)).Code);
        Assert.Equal(3, (await March(Event("http.request") + "\n" + Event(asset: "Limit", more: ("activity.argument.AssetName", "Other")), grants)).Code);
    }

    [Fact]
    public async Task TheWindowIncludesItsStartAndNotItsEnd()
    {
        string file = Save("events.jsonl", string.Join('\n',
            new[] { "2026-02-28T23:59:59.9999999Z", "2026-03-01T00:00:00.0000000Z", "2026-03-04T12:00:00.0000000Z", "2026-03-31T23:59:59.9999999Z", "2026-04-01T00:00:00.0000000Z" }
                .Select(time => Event(time: time)).Append(Event("test")).Append(Event("agent.command")).Append(Event("orchestrator.audit"))));
        var result = await Report([file, "--as-of", "2026-03-31", "--days", "31"]);
        Assert.Equal((3, 2, 3), (result.Input("events"), result.Input("outsideWindow"), result.Input("ignored")));
        Assert.Contains("Orders: 3 events, 28 of 31 days without events", result.Output);
        Assert.DoesNotContain("The events cover", result.Output);
        var process = result.Json().GetProperty("processes")[0];
        Assert.Equal((3, 28), (process.GetProperty("daysWithEvents").GetInt32(), process.GetProperty("daysWithoutEvents").GetInt32()));

        var longer = await Report([file, "--as-of", "2026-04-01T00:00:00Z"]);
        Assert.Contains("Window 2026-01-01 00:00 to 2026-04-01 00:00 UTC, 90 days", longer.Output);
        Assert.Contains("Warning: The events cover 32 of 90 days, from 2026-02-28 to 2026-03-31.", longer.Output);
        Assert.Equal(0, longer.Code);

        var none = await Report([file, "--as-of", "2025-01-01"]);
        Assert.Equal(2, none.Code);
        Assert.Contains("No event lies between", none.Error);
        Assert.False(Path.Exists(none.Folder));
    }

    [Fact]
    public async Task OnlyAccessWithoutAnyPossibleUseIsUnused()
    {
        const string assets = """{"name":"Limit","type":"Integer"},{"name":"Portal","type":"Credential"},{"name":"Theirs","type":"Text","accounts":["robot-b"]}""";
        var grants = GrantsFile(Folder("Shared", assets), Folder("Other", """{"name":"Limit"}"""), Folder("Finance/Invoices"), Folder("Sales/Invoices"));

        var named = await March(Event(asset: "limit", folder: "shared"), grants);
        Assert.Equal(1, named.Code);
        // The event does not say whether the step named another folder, and Other has a Limit too.
        Assert.Equal(["Finance/Invoices Automation User unused", "Other Limit possibly-used", "Other Automation User possibly-used", "Sales/Invoices Automation User unused",
            "Shared Limit used", "Shared Portal unused", "Shared Automation User used"], named.Statuses());

        // Without a folder the read can mean both assets, and the job can have run anywhere.
        var open = await March(Event(asset: "Limit", folder: null) + "\n" + Event("credential.read", folder: null), grants);
        Assert.Equal(0, open.Code);
        Assert.All(open.Statuses(), status => Assert.EndsWith("possibly-used", status));
        Assert.Contains("1 reads of an asset do not name it", open.Output);

        // Two folders end with this name.
        var same = await March(Event("run.completed", folder: "Invoices"), grants);
        Assert.Equal(["Finance/Invoices Automation User possibly-used", "Sales/Invoices Automation User possibly-used"],
            same.Statuses().Where(status => status.EndsWith("possibly-used", StringComparison.Ordinal)));

        // An event without an account can belong to any of them.
        var anonymous = await March(Event(asset: "Limit", user: null), grants);
        Assert.Contains("Shared Limit possibly-used", anonymous.Statuses());

        // The grants have one Portal, but not the folder of this event.
        var hidden = await March(Event("credential.read", asset: "Portal", folder: "Hidden"), grants);
        Assert.Contains("Shared Portal possibly-used", hidden.Statuses());
        Assert.Contains("1 folder names in the events are not in the grants", hidden.Output);
        // Only one folder of the grants has a Portal. The read can still belong to one that nobody could see.
        var single = await March(Event("credential.read", asset: "Portal", folder: null), grants);
        Assert.Contains("Shared Portal possibly-used", single.Statuses());

        // The step reads from another folder than the one of the job.
        var remote = await March(Event(asset: "Limit", folder: "Finance/Invoices", more: [(Prefix + "activity.argument.FolderPath", "Other")]), grants);
        Assert.Contains("Other Limit used", remote.Statuses());
        Assert.Contains("Finance/Invoices Automation User used", remote.Statuses());
        Assert.Contains("Shared Limit unused", remote.Statuses());

        // Such a path starts at the folder of the job, so it can be any folder.
        var relative = await March(Event(asset: "Limit", folder: "Finance/Invoices", more: [(Prefix + "activity.argument.FolderPath", "../Other")]), grants);
        Assert.Contains("Other Limit possibly-used", relative.Statuses());
        Assert.Contains("Finance/Invoices Automation User used", relative.Statuses());
        Assert.Contains("Shared Limit possibly-used", relative.Statuses());
    }

    [Fact]
    public async Task AReadWithoutAFolderCanBelongToAnotherFolderThanTheJob()
    {
        string grants = GrantsFile(Folder("Shared"), Folder("Finance", """{"name":"Rate"},{"name":"SAP","type":"Credential"}"""), Folder("Empty"));
        const string label = "activity.clr_type";
        // Capture is off, or the rule for the step lists no input.
        var unnamed = await March(Event(), grants);
        Assert.Equal(["Empty Automation User unused", "Finance Rate possibly-used", "Finance SAP unused", "Finance Automation User possibly-used", "Shared Automation User used"], unnamed.Statuses());
        // This activity never records the name of its credential.
        var credential = await March(Event("credential.read", more: [(Prefix + label, "UiPath.Activities.System.GetUsernamePasswordX")]), grants);
        Assert.Contains("Finance SAP possibly-used", credential.Statuses());
        Assert.Contains("Finance Automation User possibly-used", credential.Statuses());
        // The rule lists the name of the asset only.
        var named = await March(Event(asset: "Rate"), grants);
        Assert.Contains("Finance Rate possibly-used", named.Statuses());
        Assert.Contains("Finance Automation User possibly-used", named.Statuses());
        Assert.Contains("Finance SAP unused", named.Statuses());
        // The integration map shows the folder of the job once, whether the step named it or not.
        var twice = await March(Event(asset: "Rate", folder: "Finance") + "\n" + Event(asset: "Rate", folder: "Finance", more: [(Prefix + "activity.argument.FolderPath", "Finance")]), grants);
        Assert.Equal(["asset Rate 2", "folder Finance 2"], twice.Targets());
        Assert.Contains("Finance Rate used", twice.Statuses());

        // The list of assets of a folder is missing, so its role can belong to the read.
        var unread = await March(Event(asset: "Other"), GrantsFile(Folder("Shared"), Folder("Finance", unread: "\"assets\"")));
        Assert.Equal((3, "Finance Automation User possibly-used"), (unread.Code, unread.Statuses()[0]));
    }

    [Fact]
    public async Task ARuleCannotHideThatAStepReadsACredential()
    {
        string grants = GrantsFile(Folder("Shared", """{"name":"Portal","type":"Credential"},{"name":"Rate","type":"Text"},{"name":"Key","type":"Secret"}"""));
        Task<Result> Labeled(string kind, string type, string? asset = null) =>
            March(Event("mail.send") + "\n" + Event(kind, asset: asset, more: [(Prefix + "activity.clr_type", type)]), grants);
        var unnamed = await Labeled("http.request", "UiPath.Activities.System.GetUsernamePasswordX");
        Assert.Equal(["Shared Rate unused", "Shared Portal possibly-used", "Shared Automation User used", "Shared Key unused"], unnamed.Statuses());
        Assert.Contains("1 reads of an asset do not name it", unnamed.Output);
        var hidden = await Labeled("asset.read", "UiPath.Core.Activities.GetRobotCredential", "[redacted]");
        Assert.Contains("Shared Portal possibly-used", hidden.Statuses());
        Assert.Contains("Shared Rate unused", hidden.Statuses());
        // Records about a step that were not made by its own action read nothing.
        foreach (string kind in new[] { "activity.fault", "business", "run.completed", "ai.call" })
            Assert.Contains("Shared Portal unused", (await Labeled(kind, "UiPath.Activities.System.GetUsernamePasswordX")).Statuses());
    }

    [Fact]
    public async Task ANamedReadMeansOnlyAnAssetOfItsKind()
    {
        static string Portal(string type) => $$"""{"name":"Portal"{{(type.Length == 0 ? "" : $",\"type\":\"{type}\"")}}}""";
        static string Two(string first, string second) => GrantsFile(Folder("Finance", Portal(first)), Folder("Orders", Portal(second)));
        // The read does not say its folder, but the text in Orders cannot be a credential.
        var credential = await March(Event("credential.read", asset: "Portal", folder: "Finance"), Two("Credential", "Text"));
        Assert.Equal(["Finance Portal used", "Finance Automation User used", "Orders Portal unused", "Orders Automation User unused"], credential.Statuses());
        var secret = await March(Event("secret.read", asset: "Portal", folder: "Finance"), Two("Secret", "secret"));
        Assert.Contains("Orders Portal possibly-used", secret.Statuses());

        // Nothing says what this event read.
        foreach (string line in new[] { Event("http.request", asset: "Portal", folder: "Finance"), Event("business", folder: "Finance", more: [(Prefix + "property.AssetName", "Portal")]) })
        {
            var open = await March(line, Two("Credential", "Text"));
            Assert.Contains("Finance Portal possibly-used", open.Statuses());
            Assert.Contains("Orders Portal possibly-used", open.Statuses());
            Assert.Contains("asset Finance Portal 1", open.Inventory());
        }
        // The grants do not say what this is.
        foreach (string type in new[] { "", "WindowsCredential" })
        {
            foreach (string? name in new[] { "Portal", null })
                Assert.Contains("Finance Portal possibly-used", (await March(Event("credential.read", asset: name, folder: "Finance"), Two(type, "Text"))).Statuses());
            var asset = await March(Event(asset: "Portal", folder: "Finance"), Two(type, "Credential"));
            Assert.Contains("Finance Portal used", asset.Statuses());
            Assert.Contains("Orders Portal unused", asset.Statuses());
            // One event stays one event.
            var any = await March(Event("http.request", asset: "Portal", folder: "Finance"), Two(type, "Text"));
            Assert.Equal(1, any.Json().GetProperty("grants").GetProperty("entitlements")[0].GetProperty("count").GetInt32());
        }
        // A second entry without a type does not hide behind the first one.
        var twice = await March(Event("credential.read", asset: "Portal", folder: "Finance"), GrantsFile(Folder("Finance", Portal("Text") + "," + Portal(""))));
        Assert.Contains("Finance Portal possibly-used", twice.Statuses());
    }

    [Fact]
    public async Task NamesThatLookTheSameStayDifferent()
    {
        string common = new('a', SafeText.MaxLength + 50);
        foreach (var (first, second) in new[] { (common + "1", common + "2"), ("Team \u200c", "Team \u200d") })
        {
            string grants = GrantsFile(Folder(first), Folder(second));
            var result = await March(Event("http.request", folder: first + "/", more: [(Prefix + "activity.argument.RequestUrl", "https://api.example.com/")]), grants);
            Assert.Equal(["used", "unused"], result.Statuses().Select(status => status.Split(' ')[^1]));
            var both = await March(Event("http.request", folder: null, asset: first) + "\n" + Event("http.request", folder: null, asset: second));
            var targets = both.Json("observed-inventory.json").GetProperty("processes")[0].GetProperty("targets").EnumerateArray().ToArray();
            Assert.Equal([1, 1], targets.Select(target => target.GetProperty("count").GetInt32()));
            // The text itself is short and printable.
            Assert.Equal(targets[0].GetProperty("name").GetString(), targets[1].GetProperty("name").GetString());
            Assert.DoesNotMatch("\\p{Cf}", both.Text("integration-map.csv"));
            using var schema = Schema("access-schemas", "observed-inventory-1.0.0.schema.json");
            Assert.True(schema.Evaluate(both.Text("observed-inventory.json")));
        }
        // The last part of a long path still says which folder a short name means.
        var label = await March(Event("run.completed", folder: "Invoices"), GrantsFile(Folder(string.Join('/', Enumerable.Repeat(new string('b', 120), 9)) + "/Invoices")));
        Assert.EndsWith("Automation User used", Assert.Single(label.Statuses()));
        Assert.Equal(0, label.Code);
    }

    [Fact]
    public async Task NamesOnTheScreenArePrintable()
    {
        var result = await March(Event(process: "Orders\u001b[31m", user: "robot\u202e"), GrantsFile(Folder("Shared")));
        Assert.Contains("Orders?[31m: 1 events", result.Output);
        Assert.DoesNotContain('\u001b', result.Output);
        Assert.Equal("robot?", result.Json().GetProperty("grants").GetProperty("unknownAccounts")[0].GetString());
    }

    [Fact]
    public async Task AWithheldNameIsAnUnknownTargetInTheInventory()
    {
        const string secret = "password=" + Password;
        string grants = GrantsFile(Folder("Shared", $$"""{"name":"{{secret}}","type":"Credential"},{"name":"Portal","type":"Credential"}"""));
        var read = await March(Event("credential.read", asset: secret, more: [(Prefix + "activity.argument.FolderPath", "Shared")]), grants);
        Assert.Equal(["folder  Shared 1", "credential.read 1"], read.Inventory());
        Assert.Contains("credential [withheld] 1", read.Targets());
        // The full name says which of the two was read.
        Assert.Equal(["Shared Portal unused", "Shared [withheld] used", "Shared Automation User used"], read.Statuses());
        Assert.Equal(1, read.Input("withheldNames"));

        // One event with two such names counts once, under its own name.
        var queue = await March(Event("business", more: [(Prefix + "property.QueueName", secret), (Prefix + "property.StorageBucketName", secret + "2")]) + "\n"
            + Event("business", more: [(Prefix + "property.QueueName", "Orders")]));
        Assert.Equal(["queue Shared Orders 1", "folder  Shared 2", "business 1"], queue.Inventory().OrderBy(line => line[0] == 'b').ThenByDescending(line => line, StringComparer.Ordinal));
        // The same for a folder. The host is still known.
        var folder = await March(Event("http.request", folder: secret, more: [(Prefix + "activity.argument.RequestUrl", "https://api.example.com/")]) + "\n" + Event(folder: secret, asset: "Rate"));
        Assert.Equal(["asset  Rate 1", "host  api.example.com 1", "asset.read 1", "http.request 1"], folder.Inventory());
        // What this report wrote is no name for the next one.
        var again = await March(Event("credential.read", asset: "[withheld]"), grants);
        Assert.Equal(["Shared Portal possibly-used", "Shared [withheld] possibly-used", "Shared Automation User used"], again.Statuses());
        Assert.Equal(["folder  Shared 1", "credential.read 1"], again.Inventory());
        foreach (var result in new[] { read, queue, folder })
            foreach (string file in Directory.GetFiles(result.Folder)) Assert.DoesNotContain(Password, File.ReadAllText(file));
    }

    [Fact]
    public async Task NamesThatAreNotShownInFullKeepTheirOwnIds()
    {
        string secret = "password=" + Password, name = new('n', 1100);
        string Asset(string text) => $$"""{"name":"{{text}}","type":"Credential"}""";
        string grants = GrantsFile(Folder("Shared", string.Join(',', new[] { secret, secret + "2", name + "1", name + "2", "Portal" }.Select(Asset))));
        var result = await March(Event("credential.read", asset: "Portal"), grants);
        string Ids(Result report) => string.Join('\n', report.Text("entitlements.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split("\",\"")[2]));
        string[] ids = Ids(result).Split('\n');
        Assert.Equal(6, ids.Distinct().Count());
        Assert.Contains("credential:Shared:Portal", ids);
        Assert.Equal(4, ids.Count(id => System.Text.RegularExpressions.Regex.IsMatch(id, "#[0-9a-f]{16}\\z")));
        Assert.DoesNotContain(Password, Ids(result));
        Assert.Equal(Ids(result), Ids(await March(Event("credential.read", asset: "Portal"), grants, name: "again.jsonl")));
    }

    [Fact]
    public async Task AHiddenTargetOfABusinessEventStaysVisible()
    {
        var result = await March(Event("business", more: [(Prefix + "property.QueueName", "Orders"), (Prefix + "property.StorageBucketName", "[redacted]"), (Prefix + "property.Customer", "[redacted]")]));
        Assert.Equal(["folder  Shared 1", "queue Shared Orders 1", "business 1"], result.Inventory());
        var unrelated = await March(Event("business", more: [(Prefix + "property.QueueName", "Orders"), (Prefix + "property.Customer", "[redacted]")]));
        Assert.Equal(["folder  Shared 1", "queue Shared Orders 1"], unrelated.Inventory());
        // A folder that is hidden is a target too. One that is not recorded only shows as missing.
        Assert.Equal(["run.completed 1"], (await March(Event("run.completed", folder: "[redacted]"))).Inventory());
        Assert.Empty((await March(Event("run.completed", folder: null))).Inventory());
        Assert.Equal(["ai.call 1", "folder  Shared 1", "model  demo 1"], (await March(Event("ai.call", more: [("gen_ai.request.model", "demo")]))).Inventory().Order(StringComparer.Ordinal));
        // The class of the step says what it read, and the inventory says which event reported it.
        Assert.Equal(["folder  Shared 1", "http.request 1"],
            (await March(Event("http.request", more: [(Prefix + "activity.clr_type", "UiPath.Core.Activities.GetRobotCredential")]))).Inventory());
    }

    [Theory]
    [InlineData("[redacted]")]
    [InlineData("svc-[hmac:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef]")]
    [InlineData("Configuration details withheld.")]
    public async Task ANameThatSuperHidLeavesTheAccessOpen(string hidden)
    {
        string grants = GrantsFile(Folder("Finance", """{"name":"svc-robot@contoso.com","type":"Credential"}"""), Folder("Other", """{"name":"svc-robot@contoso.com","type":"Credential"}"""));
        var asset = await March(Event("credential.read", folder: "Finance", asset: hidden, more: [(Prefix + "activity.argument.FolderPath", "Finance")]), grants);
        Assert.Contains("Finance svc-robot@contoso.com possibly-used", asset.Statuses());
        Assert.Contains("Other svc-robot@contoso.com unused", asset.Statuses());
        Assert.Contains("1 reads of an asset do not name it", asset.Output);
        Assert.DoesNotContain(hidden, asset.Text("integration-map.csv") + asset.Text("observed-inventory.json"));

        var folder = await March(Event("credential.read", folder: hidden, asset: "svc-robot@contoso.com"), grants);
        Assert.All(folder.Statuses(), status => Assert.EndsWith("possibly-used", status));
        var step = await March(Event("credential.read", folder: "Finance", asset: "svc-robot@contoso.com", more: [(Prefix + "activity.argument.FolderPath", hidden)]), grants);
        Assert.Contains("Other svc-robot@contoso.com possibly-used", step.Statuses());
        var user = await March(Event("credential.read", folder: "Finance", asset: "svc-robot@contoso.com", user: hidden), grants);
        Assert.Contains("Finance svc-robot@contoso.com possibly-used", user.Statuses());
        // A mapping can say who the token stands for.
        var mapped = await March(Event("credential.read", folder: "Finance", asset: "svc-robot@contoso.com", user: hidden), grants,
            $$$"""{"accounts":{"{{{hidden}}}":"robot-a"}}""");
        Assert.Contains("Finance svc-robot@contoso.com used", mapped.Statuses());
    }

    [Fact]
    public async Task AShortFolderNameCanMeanTheRootFolderAndANestedOne()
    {
        string grants = GrantsFile(Folder("Finance"), Folder("Shared/Finance", """{"name":"Rate"}"""));
        var open = await March(Event(asset: "Rate", folder: "Finance"), grants);
        Assert.Equal((0, 3), (open.Code, open.Statuses().Length));
        Assert.All(open.Statuses(), status => Assert.EndsWith("possibly-used", status));
        Assert.Contains("Finance Automation User used", (await March(Event("run.completed", folder: "/Finance"), grants)).Statuses());
        Assert.Contains("Shared/Finance Rate used", (await March(Event(asset: "Rate", folder: "Shared/Finance"), grants)).Statuses());
        // The path of a step is complete.
        var step = await March(Event(asset: "Rate", folder: null, more: [(Prefix + "activity.argument.FolderPath", "Finance")]), grants);
        Assert.Contains("Finance Automation User used", step.Statuses());
        Assert.Contains("Shared/Finance Rate unused", step.Statuses());
        // The job can have run in any folder.
        Assert.Contains("Shared/Finance Automation User possibly-used", step.Statuses());

        // The same text means one folder for the step and two for the job.
        foreach (string path in new[] { "Finance", "finance" })
        {
            var both = await March(Event(folder: "Finance", asset: "Rate", more: [(Prefix + "activity.argument.FolderPath", path)]), grants);
            Assert.Equal(["Finance Automation User used", "Shared/Finance Rate unused", "Shared/Finance Automation User possibly-used"], both.Statuses());
            Assert.All(both.Json().GetProperty("grants").GetProperty("entitlements").EnumerateArray().Where(item => item.GetProperty("type").GetString() == "folder-role"),
                item => Assert.Equal(1, item.GetProperty("count").GetInt32()));
        }
        // Two spellings of one folder are one event.
        var root = await March(Event("http.request", folder: "/Finance", more: [(Prefix + "activity.argument.FolderPath", "Finance")]), grants);
        Assert.Equal(["Finance Automation User used", "Shared/Finance Rate unused", "Shared/Finance Automation User unused"], root.Statuses());
        Assert.Equal(1, root.Json().GetProperty("grants").GetProperty("entitlements")[0].GetProperty("count").GetInt32());
        // The other folder is certain, whatever the job folder means.
        var nested = await March(Event("http.request", folder: "Finance", more: [(Prefix + "activity.argument.FolderPath", "Shared/Finance")]), grants);
        Assert.Contains("Shared/Finance Automation User used", nested.Statuses());
        Assert.Contains("Finance Automation User possibly-used", nested.Statuses());
    }

    [Fact]
    public async Task AnAccountWithSeveralEntriesKeepsAllItsRoles()
    {
        static string Accounts(params string[] accounts) => $$"""{"path":"Shared","unread":[],"accounts":[{{string.Join(",", accounts)}}],"assets":[{"name":"Rate"}]}""";
        static string Account(string name, string? type, string role) => type == null ? $$"""{"name":"{{name}}","roles":["{{role}}"]}""" : $$"""{"name":"{{name}}","type":"{{type}}","roles":["{{role}}"]}""";
        string line = Event(asset: "Rate");
        var rows = await March(line, GrantsFile(Accounts(Account("robot-a", null, "Automation User"), Account("ROBOT-A", "DirectoryRobot", "Folder Administrator"), Account("robot-a", null, "Automation User"))));
        Assert.Equal(["Shared Rate used", "Shared Automation User used", "Shared Folder Administrator used"], rows.Statuses());
        Assert.Contains("Folder Administrator", rows.Text("entitlements.csv"));

        // Nobody can tell which of the two an event means, so neither hides the other.
        string both = GrantsFile(Accounts(Account("robot-a", "DirectoryGroup", "Reader"), Account("robot-a", "DirectoryRobot", "Automation User")));
        var shared = await March(line, both);
        Assert.Contains("Shared Automation User possibly-used", shared.Statuses());
        Assert.Contains("Shared Reader possibly-used", shared.Statuses());
        var silent = await March(Event(user: "someone"), both);
        Assert.Equal(["Shared Rate account-not-observed", "Shared Automation User account-not-observed"], silent.Statuses());
    }

    [Fact]
    public async Task RecordsOfRunsAloneDoNotMakeAnAccessUnused()
    {
        string grants = GrantsFile(Folder("Finance", """{"name":"Portal","type":"Credential"}"""), Folder("Other"));
        string runs = Event("run.started", folder: "Finance") + "\n" + Event("run.completed", folder: "Finance") + "\n" + Event("business", folder: "Finance");
        var result = await March(runs, grants);
        Assert.Equal(["Finance Portal account-not-observed", "Finance Automation User used", "Other Automation User account-not-observed"], result.Statuses());
        Assert.Contains("1 processes have only run records or business events", result.Output);
        Assert.Contains("1 robot accounts have no event of an action", result.Output);
        // Any action shows that the export has more than runs.
        var action = await March(runs + "\n" + Event("http.request", folder: "Finance"), grants);
        Assert.Contains("Finance Portal unused", action.Statuses());
        Assert.DoesNotContain("only run records", action.Output);
    }

    [Fact]
    public async Task RecordsThatOnlyAnAuditTrailWritesShowNoAction()
    {
        string grants = GrantsFile(Folder("Finance", """{"name":"Portal","type":"Credential"}"""));
        string[] own = [Event("audit.started", folder: "Finance"), Event("job.provenance", folder: "Finance"), Event("audit.gap", folder: "Finance"), Event("audit.checkpoint", folder: "Finance")];
        var result = await March(string.Join('\n', own.Append(Event("activity.fault", folder: "Finance"))), grants);
        Assert.Equal((1, 1, 4), (result.Code, result.Input("events"), result.Input("ignored")));
        Assert.Equal(["Finance Portal account-not-observed", "Finance Automation User used"], result.Statuses());
        Assert.Empty(result.Json("observed-inventory.json").GetProperty("processes")[0].GetProperty("withoutTarget").EnumerateArray());

        // The guide says to leave these files out. Their signature lines are no events.
        string signature = JsonSerializer.Serialize(new Dictionary<string, string> { [Prefix + "audit.signature.algorithm"] = "ES256", [Prefix + "audit.signature.value"] = "AAAA" });
        var signed = await March(Event(asset: "Limit") + "\n" + signature, grants);
        Assert.Equal((3, 1), (signed.Code, signed.Input("unreadable")));
    }

    [Fact]
    public async Task AsManyRowsAsAzureReturnsAreNotTheWholeResult()
    {
        string row = "2026-03-10T08:00:00Z,run.completed";
        string csv = Save("table.csv", "security.time,security.event\n" + row + "\n" + row + "\n" + row);
        string lines = Save("lines.jsonl", string.Join('\n', Enumerable.Repeat(Event(), 3)));
        async Task<int> Partial(string path, int limit)
        {
            var reader = new EventReader(new Dictionary<string, string>(), limit);
            await foreach (var _ in reader.ReadAsync(path, default)) { }
            return reader.PartialFiles;
        }
        Assert.Equal((1, 0, 0), (await Partial(csv, 3), await Partial(csv, 4), await Partial(lines, 3)));

        var full = await March("security.time,security.event\n" + string.Concat(Enumerable.Repeat(row + "\n", EventReader.AzureRows)), name: "table.csv");
        Assert.Equal(3, full.Code);
        Assert.Contains("1 files can lack results", full.Output);
        Assert.False(full.Json().GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task AccountsNeedAMappingIfTheirNamesDiffer()
    {
        string grants = GrantsFile(Folder("Shared"), Folder("People", account: "Finance Team", type: "DirectoryGroup"));
        string line = Event("run.completed", user: @"CONTOSO\svc-a");
        var without = await March(line, grants);
        Assert.Equal(1, without.Code);
        Assert.Equal(["Shared Automation User account-not-observed"], without.Statuses());
        Assert.Contains("1 robot accounts have no event", without.Output);
        Assert.Contains("1 accounts in the events are not in the grants", without.Output);
        Assert.Equal(1, without.Json().GetProperty("grants").GetProperty("skippedAccounts").GetInt32());
        Assert.Equal(@"CONTOSO\svc-a", without.Json().GetProperty("grants").GetProperty("unknownAccounts")[0].GetString());

        var with = await March(line, grants, """{"accounts":{"contoso\\SVC-A":"ROBOT-A"}}""");
        Assert.Equal(0, with.Code);
        Assert.Equal(["Shared Automation User used"], with.Statuses());
        // The robot name of Super Initialize wins, unless only the user is known.
        var robot = await March(Event("run.completed", user: "someone", more: [(Prefix + "robot.name", "robot-a")]), grants);
        var user = await March(Event("run.completed", more: [(Prefix + "robot.name", "my label")]), grants);
        Assert.Equal((0, 0), (robot.Code, user.Code));
    }

    [Fact]
    public async Task AGrantThatWasNotReadIsNeverUnused()
    {
        var result = await March(Event("run.completed"), GrantsFile(Folder("Shared", unread: "\"assets\""), Folder("Private", unread: "\"accounts\"")));
        Assert.Equal(3, result.Code);
        Assert.Contains("The grants of 2 folders could not be read completely", result.Output);
        Assert.DoesNotContain(result.Statuses(), status => status.Contains("null", StringComparison.Ordinal));
        Assert.Equal("Private", result.Json().GetProperty("grants").GetProperty("unread")[0].GetProperty("folder").GetString());
    }

    [Fact]
    public async Task NoSecretAndNoFormulaReachesAFile()
    {
        string[] lines =
        [
            Event("http.request", more: [(Prefix + "activity.argument.RequestUrl", $"https://admin:{Password}@api.example.com/{Password}?key={Password}")]),
            Event("database.execute", more: [(Prefix + "activity.argument.ConnectionString", $"Server=sql01;Database=Orders;User Id=sa;Password={Password}")]),
            Event("process.start", more: [(Prefix + "activity.argument.FileName", $"tool.exe /p {Password}"), (Prefix + "activity.argument.Arguments", Password)]),
            Event(asset: "password=" + Password),
            Event(asset: "=HYPERLINK(\"https://evil.example\")", process: "+cmd|' /C calc'!A0", folder: "@SUM(A1)")
        ];
        var result = await March(string.Join('\n', lines), GrantsFile(Folder("@SUM(A1)", """{"name":"-1+1","type":"Credential"}""")));
        Assert.Equal(1, result.Code);
        Assert.Equal(1, result.Input("withheldNames"));
        foreach (string file in Directory.GetFiles(result.Folder))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain(Password, text);
            Assert.DoesNotContain("admin", text);
            Assert.DoesNotContain("sa;", text);
            if (!file.EndsWith(".csv", StringComparison.Ordinal)) continue;
            Assert.DoesNotMatch("(^|,)\"[=+@-]", text);
            Assert.DoesNotMatch("(?<!\r)\n", text);
        }
        Assert.Contains("\"'=HYPERLINK(\"\"https://evil.example\"\")\"", result.Text("integration-map.csv"));
        Assert.Contains("\"'-1+1\"", result.Text("unused-access.csv"));
        Assert.Contains("host api.example.com 1", result.Targets());
        Assert.DoesNotContain(Password, result.Output);
        Assert.Equal("\"'＝1\"", ReportWriter.Cell("＝1"));
        Assert.Equal("\"'\t=1\"", ReportWriter.Cell("\t=1"));
    }

    [Fact]
    public async Task WithoutGrantsNoAccessIsJudged()
    {
        var result = await March(Event());
        Assert.Equal(0, result.Code);
        Assert.Contains("No grants were given", result.Output);
        Assert.Equal(["integration-map.csv", "observed-inventory.json", "report.json"], Directory.GetFiles(result.Folder).Select(Path.GetFileName).Order());
        var process = result.Json("observed-inventory.json").GetProperty("processes")[0];
        Assert.Equal("asset.read", process.GetProperty("withoutTarget")[0].GetProperty("event").GetString());
        using var schema = Schema("access-schemas", "observed-inventory-1.0.0.schema.json");
        Assert.True(schema.Evaluate(result.Text("observed-inventory.json")));
        var unnamed = await March(Event(process: null, folder: null));
        Assert.True(schema.Evaluate(unnamed.Text("observed-inventory.json")));
    }

    [Fact]
    public void ADocumentedLimitStopsTheReportInsteadOfLeavingOutTargets()
    {
        var log = new UsageLog(new(new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), 90), (_, user) => user, 3);
        void Add(string asset)
        {
            var record = EventRecord.Parse(Event(asset: asset))!;
            log.Add(record.Validate()!.Value, record);
        }
        for (int i = 0; i < 100; i++) Add("A" + i % 2);
        Assert.Equal(3, log.Targets.Count);
        var failure = Assert.Throws<InvalidDataException>(() => Add("B"));
        Assert.Contains("more than 3 different combinations", failure.Message);

        var small = new UsageLog(log.Window, (_, user) => user);
        var folder = new GrantedFolder("Shared", [], [new("robot-a", ["One", "Two"])], [new("Limit")]);
        var grants = new Grants(Grants.TypeName, "1.0.0", "2026-03-31T10:00:00Z", [folder]);
        Assert.Equal(3, new AccessReview(small, grants, 3).Entitlements.Count);
        Assert.Throws<InvalidDataException>(() => new AccessReview(small, grants, 2));
    }

    [Theory]
    [InlineData("{\"columns\":{\"A\":\"unknown.field\"}}", null)]
    [InlineData("{\"columns\":[]}", null)]
    [InlineData("{\"other\":{}}", null)]
    [InlineData("{\"accounts\":{\"a\":\"" + Password, null)]
    [InlineData(null, "{\"type\":\"other\"}")]
    [InlineData(null, "{\"folders\":\"" + Password)]
    [InlineData(null, """{"type":"io.github.marius_bughiu.super.access.grants","schemaVersion":"2.0.0","collected":"2026-03-31T10:00:00Z","folders":[]}""")]
    [InlineData(null, """{"type":"io.github.marius_bughiu.super.access.grants","schemaVersion":"1.0.0","collected":"2026-03-31T10:00:00Z","folders":[{"path":"A","accounts":[],"assets":[]}]}""")]
    [InlineData(null, """{"type":"io.github.marius_bughiu.super.access.grants","schemaVersion":"1.0.0","collected":"2026-03-31T10:00:00Z","folders":[{"path":"A","unread":[],"accounts":[],"assets":[]},{"path":"a","unread":[],"accounts":[],"assets":[]}]}""")]
    public async Task AWrongFileIsRefusedWithoutItsText(string? mapping, string? grants)
    {
        var result = await March(Event(), grants, mapping);
        Assert.Equal(2, result.Code);
        Assert.StartsWith("The ", result.Error);
        Assert.DoesNotContain(Password, result.Error);
        Assert.False(Path.Exists(result.Folder));
    }

    [Theory]
    [InlineData("--days", "0")]
    [InlineData("--days", "3661")]
    [InlineData("--as-of", "31.03.2026")]
    [InlineData("--as-of", "2026-03-31T10:00:00")]
    [InlineData("--unknown", "x")]
    [InlineData("--grants")]
    public async Task WrongOptionsShowTheUsage(params string[] options)
    {
        var result = await Report([Save("events.jsonl", Event()), .. options]);
        Assert.Equal(2, result.Code);
        Assert.StartsWith("super access usage-report", result.Error);
    }

    [Fact]
    public async Task AFailureLeavesNothingBehind()
    {
        string file = Save("events.jsonl", Event(time: "2026-03-10T08:00:00Z"));
        var cancelled = await Report([file, "--as-of", "2026-03-31"], new(true));
        Assert.Equal((2, "Cancelled."), (cancelled.Code, cancelled.Error.Trim()));
        var missing = await Report([Path.Combine(_folder, "missing.jsonl")]);
        Assert.Equal(2, missing.Code);
        Assert.DoesNotContain("missing.jsonl", missing.Error);
        Directory.CreateDirectory(Path.Combine(_folder, "empty"));
        Assert.Equal(2, (await Report([Path.Combine(_folder, "empty")])).Code);
        Directory.CreateDirectory(Path.Combine(_folder, $"report-{_reports}"));
        var exists = await Report([file, "--as-of", "2026-03-31"]);
        Assert.Equal((2, "The output folder exists. Choose a new one."), (exists.Code, exists.Error.Trim()));
        Assert.Empty(Directory.GetFiles(exists.Folder));
        Assert.Empty(Directory.GetDirectories(_folder, ".super-*"));
        using var output = new StringWriter();
        Assert.Equal(0, await AccessCommand.RunAsync(["access", "usage-report", "--help"], output, output, default));
        Assert.Contains("3 incomplete", output.ToString());
        Assert.Equal(2, await AccessCommand.RunAsync(["access", "other"], output, output, default));
    }

    [Fact]
    public async Task ReadersHandleEveryCutOfTheirBuffer()
    {
        using var output = new MemoryStream();
        var expected = new List<string>();
        for (int i = 0; i < 400; i++)
        {
            string line = new((char)('a' + i % 26), i * 7);
            expected.Add(line.Length > 2000 ? "?" : line);
            output.Write(Encoding.UTF8.GetBytes(line + "\n"));
        }
        output.Position = 0;
        var reader = new LineReader(output, 2000);
        var actual = new List<string>();
        while (await reader.ReadAsync(default)) actual.Add(reader.TooLong ? "?" : Encoding.UTF8.GetString(reader.Line.Span));
        Assert.Equal(expected, actual);

        var csv = new CsvReader(new StringReader("a,\"b\r\n\"\"c\"\"\",\r\n\"\",x\"y,z"));
        Assert.Equal(["a", "b\r\n\"c\"", ""], await csv.ReadAsync(default));
        Assert.Equal(["", "x\"y", "z"], await csv.ReadAsync(default));
        Assert.Null(await csv.ReadAsync(default));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await new CsvReader(new StringReader("\"a")).ReadAsync(default));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await new CsvReader(new StringReader("\"" + new string('a', CsvReader.MaxRecord))).ReadAsync(default));
    }
}
