using System.Activities;
using System.Data;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Super.Edi.Activities.Tests;

public sealed class ActivityTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("super-edi-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Save(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, (encoding ?? new UTF8Encoding(false)).GetBytes(text));
        return path;
    }

    [Fact]
    public void ParseAndBuildReproduceAFileByteForByte()
    {
        foreach (var (text, edifact) in new[] { (Make.X12, false), (Make.Edifact, true) })
        {
            var path = Save("in.edi", text);
            var json = (string)Make.Run(edifact ? new ParseEdifact { FilePath = path } : new ParseX12 { FilePath = path })["Json"];
            var target = Path.Combine(_folder, "out.edi");
            var output = Make.Run(edifact ? new BuildEdifact { Json = json, OutputPath = target } : new BuildX12 { Json = json, OutputPath = target })["Output"];
            Assert.Equal(text, output);
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(target));
            ParseEdiActivity parse = edifact ? new ParseEdifact { FilePath = path } : new ParseX12 { FilePath = path };
            var tables = Make.Run<DataSet>(parse, one => parse.Tables = one);
            var input = new InArgument<DataSet>(_ => tables);
            Assert.Equal(text, Make.Run(edifact ? new BuildEdifact { Tables = input } : new BuildX12 { Tables = input })["Output"]);
        }
    }

    [Fact]
    public void JsonHasSegmentsAsArraysBelowTheirEnvelope()
    {
        using var json = JsonDocument.Parse((string)Make.Run(new ParseEdifact { Text = Make.Edifact })["Json"]);
        var interchange = json.RootElement.GetProperty("interchanges")[0];
        Assert.Equal("""["UNZ","1","77"]""", interchange.GetProperty("trailer").GetRawText().Replace("\n", "").Replace("\r", "").Replace(" ", ""));
        var message = interchange.GetProperty("groups")[0].GetProperty("transactions")[0];
        Assert.False(interchange.GetProperty("groups")[0].TryGetProperty("header", out _));
        Assert.Equal("ORDERS", message.GetProperty("header")[2][0].GetString());
        Assert.Equal("Don't bend? 5+5: ok", message.GetProperty("segments")[2][4].GetString());
    }

    [Fact]
    public void BuildCorrectsCountsAndControlNumbers()
    {
        const string json = """
            {"interchanges":[{"header":["ISA","00","","00","","ZZ","A","ZZ","B","261201","0930","U","00401","7","0","T",":"],"trailer":["IEA","9","9"],
              "groups":[{"header":["GS","XX","A","B","20261201","0930",7,"X","004010"],
                "transactions":[{"header":["ST","100","0001"],"segments":[["REF",["a","b"],{"repeats":["c"]}]],"trailer":["SE","99","x"]}]}]}]}
            """;
        Assert.Equal("ISA*00*          *00*          *ZZ*A              *ZZ*B              *261201*0930*U*00401*000000007*0*T*:~GS*XX*A*B*20261201*0930*7*X*004010~"
            + "ST*100*0001~REF*a:b*c~SE*3*0001~GE*1*7~IEA*1*000000007~", Make.Run(new BuildX12 { Json = json })["Output"]);
    }

    [Theory]
    [InlineData("""{"interchanges":[]} x""", "not valid. See line 1")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("""{"format":"EDIFACT","interchanges":[]}""", "at format must be X12")]
    [InlineData("""{"interchanges":[]}""", "no interchange to write")]
    [InlineData("""{"interchanges":[{"header":["GS"],"groups":[]}]}""", "not a ISA segment")]
    [InlineData("""{"interchanges":[{"header":["ISA"],"groups":[]}]}""", "Element 13 of the ISA segment is empty")]
    [InlineData("""{"interchanges":[{"groups":[]}]}""", "at interchanges[0] needs 'header'")]
    [InlineData("""{"interchanges":[{"header":["ISA"],"groups":[],"extra":"secret"}]}""", "unknown or occurs twice")]
    [InlineData("""{"interchanges":[{"header":["ISA"],"delimiters":{"element":"secret"},"groups":[]}]}""", "delimiters.element must be one character")]
    public void WrongJsonIsExplained(string json, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => Make.Run(new BuildX12 { Json = json })).Message;
        Assert.Contains(message, error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public void ASegmentListCannotContainATrailer()
    {
        var json = ((string)Make.Run(new ParseX12 { Text = Make.X12 })["Json"]).Replace("\"PID\"", "\"SE\"");
        Assert.Contains("contains SE", Assert.Throws<InvalidDataException>(() => Make.Run(new BuildX12 { Json = json })).Message);
    }

    [Fact]
    public void RemovedRowsLeaveEmptyValuesAndNewOrderIsAnError()
    {
        var tables = DocumentTables.Write(Make.Read(Make.X12));
        var elements = tables.Tables["Elements"]!;
        foreach (var row in elements.Select("SegmentId = 'BEG' AND Element = 1")) elements.Rows.Remove(row);
        Assert.Contains("BEG**NE*PO-1001", DocumentTables.Read(tables, EdiFormat.X12).ToText());
        elements.Rows[3]["Element"] = 1;
        Assert.Contains("Row 4 of the table Elements has a position", Assert.Throws<InvalidDataException>(() => DocumentTables.Read(tables, EdiFormat.X12)).Message);
        elements.Rows[3]["Element"] = 999_999;
        Assert.Contains("leaves out", Assert.Throws<InvalidDataException>(() => DocumentTables.Read(tables, EdiFormat.X12)).Message);
        elements.Rows[3]["Element"] = DBNull.Value;
        Assert.Contains("needs a whole number in Element", Assert.Throws<InvalidDataException>(() => DocumentTables.Read(tables, EdiFormat.X12)).Message);
    }

    [Fact]
    public void FailOnIssuesDecidesBetweenAnErrorAndATable()
    {
        var text = Make.X12.Replace("SE*9*", "SE*8*");
        var error = Assert.Throws<InvalidDataException>(() => Make.Run(new ParseX12 { Text = text }));
        Assert.Equal("Segment 11 (SE), element 1: The count is wrong. The transaction has 9 segments. Turn off FailOnIssues to get all problems in Issues.", error.Message);
        var result = Make.Run(new ParseX12 { Text = text, FailOnIssues = false });
        Assert.Equal("11", Make.Column((DataTable)result["Issues"], "Segment"));
        Assert.Contains("PO-1001", (string)result["Json"]);
    }

    [Fact]
    public void TheEncodingIsStrictInBothDirections()
    {
        var text = Make.X12.Replace("Blue cup", "Caf\u00e9 cup");
        var path = Save("latin.edi", text, Encoding.Latin1);
        Assert.Contains("does not match its encoding", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseX12 { FilePath = path })).Message);
        foreach (var name in new[] { "iso-8859-1", "windows-1252" })
        {
            var json = (string)Make.Run(new ParseX12 { FilePath = path, Encoding = name })["Json"];
            Assert.Contains("Caf\u00e9 cup", json);
            var target = Path.Combine(_folder, name);
            Make.Run(new BuildX12 { Json = json, OutputPath = target, Encoding = name });
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(target));
            var error = Assert.Throws<InvalidDataException>(() => Make.Run(new BuildX12 { Json = json.Replace('\u00e9', '\u4e00'), OutputPath = target, Encoding = name })).Message;
            Assert.StartsWith("Segment 8 (PID): A value has a character that the encoding does not have.", error);
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(target));
        }
        Assert.Contains("The encoding 'nope'", Assert.Throws<ArgumentException>(() => Make.Run(new ParseX12 { FilePath = path, Encoding = "nope" })).Message);
        // Half of a character at the end of the file.
        File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes(Make.X12), 0xC3]);
        Assert.Contains("does not match its encoding", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseX12 { FilePath = path })).Message);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("iso-8859-1")]
    [InlineData("windows-1252")]
    public void NothingIsLostBetweenTheBlocksOfALargeFile(string name)
    {
        // Lengths without a common factor move every kind of segment across the borders of the blocks.
        var lines = string.Concat(Enumerable.Range(1, 9000).Select(at => $"N1*{at}*\u00e9{new string('x', at % 7)}~\r\n"));
        var text = Make.X12.Replace("SE*4*0002", lines + "SE*9004*0002");
        var path = Path.Combine(_folder, name);
        // The provider returns null for the encodings that .NET has itself.
        File.WriteAllText(path, text, CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name));
        var json = (string)Make.Run(new ParseX12 { FilePath = path, Encoding = name })["Json"];
        Assert.Equal(text, Make.Run(new BuildX12 { Json = json })["Output"]);
    }

    [Fact]
    public void WrongCombinationsOfInputsAreRefused()
    {
        static string Error(Activity activity) => Assert.Throws<ArgumentException>(() => Make.Run(activity)).Message;
        Assert.Contains("Set either FilePath or Text", Error(new ParseX12()));
        Assert.Contains("Set either FilePath or Text", Error(new ParseEdifact { Text = "x", FilePath = "y" }));
        Assert.Contains("Set either Json or Tables", Error(new BuildX12()));
        Assert.Contains("only used together with Header", Error(new BuildX12 { Json = "{}", ControlNumber = "1" }));
        Assert.Contains("exactly one transaction type", Error(new BuildX12 { Json = "{}", ControlNumber = "1", Header = "ISA" }));
        foreach (var number in new[] { "", "0", "1234567890", "12a" })
            Assert.Contains("from 1 to 999999999", Error(new BuildX12 { Json = "{}", ControlNumber = number, Header = "ISA", Map = Make.X12Map }));
        Assert.Contains("1 to 14 characters", Error(new BuildEdifact { Json = "{}", ControlNumber = "123456789012345", Header = "UNB", Map = Make.EdifactMap }));
        Assert.Contains("Header is not valid. It needs one ISA and one GS", Error(new BuildX12 { Json = """{"OrderNumber":"1","Lines":[{}]}""", ControlNumber = "1", Header = Make.IsaStart + "000000042*0*T*:~", Map = Make.X12Map }));
        Assert.Contains("X12 and not EDIFACT", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseEdifact { Text = Make.X12 })).Message);
        Assert.Contains("EDIFACT and not X12", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseX12 { Text = Make.Edifact })).Message);
    }

    [Theory]
    [InlineData("BuildX12")]
    [InlineData("BuildEdifact")]
    public void TheExamplesOfTheReferenceRun(string name)
    {
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Reference", name + ".md"));
        var xaml = page[page.IndexOf("<super:")..page.LastIndexOf("```")].Replace("answer.", Path.Combine(_folder, "answer."));
        var workflow = System.Activities.XamlIntegration.ActivityXamlServices.Load(new StringReader(
            $"""<Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities">{xaml}</Activity>"""));
        Make.Run(workflow);
        Assert.Contains("PO-1", Make.Read(File.ReadAllText(Assert.Single(Directory.GetFiles(_folder)))).ToText());
    }

    [Fact]
    public void SplitWritesOneValidFilePerTransaction()
    {
        var path = Save("orders.x12", Make.X12);
        var folder = Path.Combine(_folder, "parts");
        var result = Make.Run(new SplitEdiInterchange { FilePath = path, OutputFolder = folder });
        var files = (string[])result["Files"];
        Assert.Equal(["orders-000001.x12", "orders-000002.x12"], files.Select(Path.GetFileName));
        Assert.Empty((string[])result["Interchanges"]);
        Assert.Equal(Make.X12[..Make.X12.IndexOf("ST*850*0002")] + "GE*1*42~\r\nIEA*1*000000042~\r\n", File.ReadAllText(files[0]));
        Assert.Contains("PO-1002", File.ReadAllText(files[1]));
        // A second run must not replace the parts of the first one.
        Assert.Throws<IOException>(() => Make.Run(new SplitEdiInterchange { FilePath = path, OutputFolder = folder }));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public void AFailedSplitLeavesNoFiles()
    {
        var folder = Path.Combine(_folder, "parts");
        var text = Make.X12.Replace("SE*4*", "SE*5*");
        Assert.Throws<InvalidDataException>(() => Make.Run(new SplitEdiInterchange { Text = text, OutputFolder = folder }));
        Assert.Throws<InvalidDataException>(() => Make.Run(new SplitEdiInterchange { Text = Make.X12[..^30], OutputFolder = folder }));
        Assert.Empty(Directory.GetFiles(folder));
        var result = Make.Run(new SplitEdiInterchange { Text = text, OutputFolder = folder, FailOnIssues = false });
        Assert.Equal(["interchange-000001.edi", "interchange-000002.edi"], ((string[])result["Files"]).Select(Path.GetFileName));
        Assert.Equal("15", Make.Column((DataTable)result["Issues"], "Segment"));
    }

    [Fact]
    public void ALongHeaderCannotFillTheDisk()
    {
        var text = Make.Edifact.Replace("NORTHWIND:14", new string('x', 5000));
        Assert.Contains("Segment 1 (UNB): The header is longer", Assert.Throws<InvalidDataException>(() => Make.Run(new SplitEdiInterchange { Text = text })).Message);
    }

    [Fact]
    public void SplitKeepsGroupsInterchangesAndSegmentsBeforeTheFirstGroup()
    {
        var groups = Make.X12.Replace("GS*", "TA1*000000001*x~\r\nGS*").Replace("GE*2*42~\r\n", "GE*2*42~\r\nGS*PO*A*B*20261201*0930*43*X*005010~\r\nST*850*0001~\r\nSE*2*0001~\r\nGE*1*43~\r\n").Replace("IEA*1", "IEA*2");
        var parts = (string[])Make.Run(new SplitEdiInterchange { Text = groups + Make.X12, SplitBy = EdiSplitLevel.Group })["Interchanges"];
        Assert.Equal(4, parts.Length);
        Assert.EndsWith("TA1*000000001*x~\r\nIEA*0*000000042~\r\n", parts[0]);
        Assert.Equal(Make.X12, parts[1]);
        Assert.Contains("GE*1*43~\r\nIEA*1*", parts[2]);
        Assert.Equal([groups, Make.X12], (string[])Make.Run(new SplitEdiInterchange { Text = groups + Make.X12, SplitBy = EdiSplitLevel.Interchange })["Interchanges"]);
    }

    [Fact]
    public async Task ACanceledSplitStopsAndDeletesItsFiles()
    {
        // More segments than any machine reads before the workflow is canceled.
        var path = Path.Combine(_folder, "large.edi");
        await using (var file = new StreamWriter(path))
        {
            file.Write(Make.IsaStart + "000000042*0*T*:~GS*PO*A*B*20261201*0930*1*X*005010~");
            for (int at = 1; at <= 400_000; at++) file.Write($"ST*850*{at}~REF*A*B~REF*A*B~REF*A*B~SE*5*{at}~");
        }
        var folder = Path.Combine(_folder, "parts");
        var ended = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var application = new WorkflowApplication(new SplitEdiInterchange { FilePath = path, OutputFolder = folder, SplitBy = EdiSplitLevel.Group })
        {
            Completed = done => ended.SetResult(done.CompletionState)
        };
        application.Run();
        while (!Directory.Exists(folder) || Directory.GetFiles(folder).Length == 0) await Task.Delay(5);
        application.Cancel(TimeSpan.FromMinutes(5));
        Assert.Equal(ActivityInstanceState.Canceled, await ended.Task);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task SeveralRunsOfOneActivityDoNotShareState()
    {
        var activity = new ParseX12 { Text = new InArgument<string>(context => context.GetValue<string>("Text")) };
        var workflow = new DynamicActivity { Properties = { new DynamicActivityProperty { Name = "Text", Type = typeof(InArgument<string>) }, new DynamicActivityProperty { Name = "Json", Type = typeof(OutArgument<string>) } } };
        activity.Text = new InArgument<string>(new System.Activities.Expressions.ArgumentValue<string>("Text"));
        activity.Json = new OutArgument<string>(new System.Activities.Expressions.ArgumentReference<string>("Json"));
        workflow.Implementation = () => activity;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(at => Task.Run(() =>
        {
            var json = (string)WorkflowInvoker.Invoke(workflow, new Dictionary<string, object> { ["Text"] = Make.X12.Replace("PO-1001", $"PO-{at}-") })["Json"];
            Assert.Contains($"PO-{at}-", json);
        })));
    }

    private const string PlainX12 = """
        {"interchanges":[{"header":["ISA","00","","00","","ZZ","A","ZZ","B","261201","0930","^","00501","7","0","T",":"],
          "groups":[{"header":["GS","XX","A","B","20261201","0930",7,"X","005010"],"transactions":[{"header":["ST","100","0001"],"segments":[["REF",VALUE]]}]}]}]}
        """;
    private const string PlainEdifact = """
        {"interchanges":[{"header":["UNB",["UNOC",4],"A","B",["20261201","0930"],"1"],"groups":[{"transactions":[{"header":["UNH","1",["X","D","1","UN"]],"segments":[["FTX",VALUE]]}]}]}]}
        """;

    [Theory]
    [InlineData("")]
    [InlineData("\"delimiters\":{\"repetition\":null},")]
    public void TheHeaderGivesTheRepetitionSeparator(string delimiters)
    {
        string x12 = PlainX12.Replace("{\"header\":[\"ISA\"", "{" + delimiters + "\"header\":[\"ISA\""), edifact = PlainEdifact.Replace("{\"header\":[\"UNB\"", "{" + delimiters + "\"header\":[\"UNB\"");
        Assert.Contains("REF*a^b~", (string)Make.Run(new BuildX12 { Json = x12.Replace("VALUE", """{"repeats":["a","b"]}""") })["Output"]);
        Assert.Contains("element 1: The value contains a delimiter", Assert.Throws<InvalidDataException>(() => Make.Run(new BuildX12 { Json = x12.Replace("VALUE", "\"a^b\"") })).Message);
        Assert.Contains("FTX+a*b'", (string)Make.Run(new BuildEdifact { Json = edifact.Replace("VALUE", """{"repeats":["a","b"]}""") })["Output"]);
        var output = (string)Make.Run(new BuildEdifact { Json = edifact.Replace("VALUE", "\"A*B\"") })["Output"];
        Assert.Contains("FTX+A?*B'", output);
        Assert.Equal("A*B", Make.Read(output).Interchanges[0].Groups[0].Transactions[0].Segments[0].Text(1));
        // Syntax version 3 has no repetitions, with or without a separator in the JSON text.
        edifact = edifact.Replace("[\"UNOC\",4]", "[\"UNOC\",3]").Replace("null", "\"*\"");
        Assert.Contains("FTX+A*B'", (string)Make.Run(new BuildEdifact { Json = edifact.Replace("VALUE", "\"A*B\"") })["Output"]);
        Assert.Contains("no repetition separator", Assert.Throws<InvalidDataException>(() => Make.Run(new BuildEdifact { Json = edifact.Replace("VALUE", """{"repeats":["a","b"]}""") })).Message);
    }

    [Fact]
    public void TablesWithoutInterchangesUseTheHeaderToo()
    {
        foreach (var text in new[] { "UNB+UNOC:4+A+B+20261201:0930+1'UNH+1+X:D:1:UN'FTX+a?*b+c*d'UNT+3+1'UNZ+1+1'",
            (string)Make.Run(new BuildX12 { Json = PlainX12.Replace("VALUE", """{"repeats":["a","b"]}""") })["Output"] })
        {
            var document = Make.Read(text);
            var tables = DocumentTables.Write(document);
            tables.Tables.Remove("Interchanges");
            Assert.Equal(text, DocumentTables.Read(tables, document.Format).ToText());
        }
    }

    [Theory]
    [InlineData("\"repetition\":\"^\"")]
    [InlineData("\"release\":null")]
    [InlineData("\"element\":\"|\"")]
    public void OtherDelimitersNeedAUna(string delimiter)
    {
        var json = PlainEdifact.Replace("VALUE", "\"a?*^b\"").Replace("{\"header\":[\"UNB\"", "{\"delimiters\":{\"una\":false," + delimiter + "},\"header\":[\"UNB\"");
        Assert.Contains("needs a UNA", Assert.Throws<InvalidDataException>(() => Make.Run(new BuildEdifact { Json = json })).Message);
        if (!delimiter.Contains("null"))
            Assert.Equal("a?*^b", Make.Read((string)Make.Run(new BuildEdifact { Json = json.Replace("false", "true") })["Output"]).Interchanges[0].Groups[0].Transactions[0].Segments[0].Text(1));
    }

    [Theory]
    [InlineData("BIN")]
    [InlineData("BDS")]
    [InlineData("UNO")]
    public void BinarySegmentsAreNotWritten(string id)
    {
        Activity build = id == "UNO" ? new BuildEdifact { Json = PlainEdifact.Replace("FTX", id).Replace("VALUE", "\"6\",\"secret\"") }
            : new BuildX12 { Json = PlainX12.Replace("REF", id).Replace("VALUE", "\"6\",\"secret\"") };
        var error = Assert.Throws<InvalidDataException>(() => Make.Run(build)).Message;
        Assert.EndsWith($"({id}): Binary data is not supported.", error);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("unicode-1-1-utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public void FilesHaveNoByteOrderMark(string name)
    {
        var expected = Encoding.GetEncoding(name).GetBytes(Make.X12);
        var path = Path.Combine(_folder, "in.edi");
        File.WriteAllBytes(path, expected);
        var target = Path.Combine(_folder, "out.edi");
        Make.Run(new BuildX12 { Json = (string)Make.Run(new ParseX12 { FilePath = path, Encoding = name })["Json"], OutputPath = target, Encoding = name });
        Assert.Equal(expected, File.ReadAllBytes(target));
        Make.Run(new SplitEdiInterchange { FilePath = path, Encoding = name, OutputFolder = Path.Combine(_folder, "parts"), SplitBy = EdiSplitLevel.Interchange });
        Assert.Equal(expected, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(_folder, "parts")))));
        // A byte that does not fit is still an error.
        File.WriteAllBytes(path, [.. expected, 0xC3]);
        Assert.Contains("does not match its encoding", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseX12 { FilePath = path, Encoding = name })).Message);
    }

    [Fact]
    public void HalfOfACharacterAtTheStartOfABlockIsAnEncodingError()
    {
        var path = Path.Combine(_folder, "in.edi");
        File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes(Make.X12.Replace("Blue cup", new string('x', 40_000)))[..(32 * 1024)], 0xC3]);
        Assert.Contains("does not match its encoding", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseX12 { FilePath = path })).Message);
    }
}
