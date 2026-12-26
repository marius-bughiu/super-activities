using System.Data;
using System.Text.Json;
using Xunit;

namespace Super.Edi.Activities.Tests;

public sealed class MapTests
{
    private static readonly DateTime Time = new(2026, 12, 2, 8, 5, 0);

    private static (JsonElement Data, DataTable Issues) Parse(string text, string map, EdiFormat format = EdiFormat.X12, int transaction = 0)
    {
        var issues = new Issues();
        var document = Make.Read(text, issues);
        var one = document.Interchanges[0].Groups[0].Transactions[transaction];
        var parsed = Assert.Single(EdiMap.Parse(map, format));
        Assert.True(parsed.Matches(format, one.Header));
        one.Mapped = (parsed, MapReader.Read(parsed, one, issues));
        using var json = JsonDocument.Parse(DocumentJson.Write(document));
        return (json.RootElement.GetProperty("interchanges")[0].GetProperty("groups")[0].GetProperty("transactions")[transaction].GetProperty("data").Clone(), issues.ToTable());
    }

    [Fact]
    public void SegmentsBecomeNamedFieldsAndLoops()
    {
        var (data, issues) = Parse(Make.X12, Make.X12Map);
        Assert.Empty(issues.Rows);
        Assert.Equal(("PO-1001", "Test Warehouse", "Test Office"),
            (data.GetProperty("OrderNumber").GetString(), data.GetProperty("ShipTo").GetString(), data.GetProperty("Buyer").GetString()));
        var lines = data.GetProperty("Lines");
        Assert.Equal((2, "12.50", "B-2"), (lines.GetArrayLength(), lines[0].GetProperty("Price").GetString(), lines[1].GetProperty("Sku").GetString()));
        Assert.Equal(["Blue cup", "Fragile"], lines[0].GetProperty("Descriptions").EnumerateArray().Select(one => one.GetProperty("Text").GetString()));
        Assert.Equal(0, lines[1].GetProperty("Descriptions").GetArrayLength());
    }

    [Fact]
    public void EdifactComponentsAreAddressedByNumber()
    {
        var (data, issues) = Parse(Make.Edifact, Make.EdifactMap, EdiFormat.Edifact);
        Assert.Empty(issues.Rows);
        Assert.Equal(("20261201", "Don't bend? 5+5: ok"), (data.GetProperty("OrderDate").GetString(), data.GetProperty("Note").GetString()));
        Assert.Equal("B-2", data.GetProperty("Lines")[1].GetProperty("Sku").GetString());
    }

    [Theory]
    [InlineData("BEG*00*NE*PO-1001**20261201", "BEG*05*NE*secret**20261201", "Segment 4 (BEG)", "The map has no entry for this segment here.")]
    [InlineData("N1*BY*Test Office", "N1*BY*Test Office*secret", "Segment 6 (N1), element 3", "The map has no field for this element.")]
    [InlineData("N1*BY*Test Office", "N1*BY*Test Office:secret", "Segment 6 (N1), element 2", "The map has no field for component 2 of this element.")]
    [InlineData("N1*BY*Test Office", "N1*BY*Test Office^secret", "Segment 6 (N1), element 2", "The map has no field for repetition 2, this element.")]
    [InlineData("N1*BY*Test Office", "N1*BY*Test Office~\r\nN1*BY*secret", "Segment 7 (N1)", "The map has no entry for this segment here.")]
    public void NothingIsLostWithoutAnIssue(string old, string changed, string place, string message)
    {
        var issues = new Issues();
        var document = Make.Read(Make.X12.Replace(old, changed).Replace("SE*9", old.Length > 0 && changed.Contains("~") ? "SE*10" : "SE*9"), issues);
        Assert.Equal(0, issues.Count);
        MapReader.Read(EdiMap.Parse(Make.X12Map, EdiFormat.X12)[0], document.Interchanges[0].Groups[0].Transactions[0], issues);
        var error = Assert.Throws<InvalidDataException>(issues.ThrowIfAny).Message;
        Assert.StartsWith(place, error);
        Assert.Contains(message, error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public void IgnoreUnmappedReadsOnlyTheNamedValues()
    {
        var (data, issues) = Parse(Make.X12, """{"transaction":"850","ignoreUnmapped":true,"segments":[{"id":"BEG","fields":{"Number":3}},{"loop":"Lines","segments":[{"id":"PO1","fields":{"Sku":7}}]}]}""");
        Assert.Empty(issues.Rows);
        Assert.Equal("""{"Number":"PO-1001","Lines":[{"Sku":"A-1"},{"Sku":"B-2"}]}""", JsonSerializer.Serialize(data));
    }

    [Fact]
    public void MissingRequiredPartsAreIssues()
    {
        var text = Make.X12.Replace("BEG*00*NE*PO-1002**20261201~\r\nPO1*1*7*EA*1**VN*C-3~\r\nSE*4", "SE*2");
        var (data, issues) = Parse(text, Make.X12Map, transaction: 1);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("OrderNumber").ValueKind);
        Assert.Equal("SE|SE", Make.Column(issues, "SegmentId"));
        Assert.Equal("42/0002|42/0002", Make.Column(issues, "Reference"));
        Assert.Equal("The map requires the segment BEG in Orders before this segment.|The map requires the loop Lines in Orders before this segment.", Make.Column(issues, "Message"));
    }

    [Fact]
    public void TheInnerLoopWinsAndTheSummaryBelongsToTheTransaction()
    {
        const string map = """
            {"transaction":"1","segments":[{"id":"REF","fields":{"Head":1}},
              {"loop":"A","segments":[{"id":"LX","fields":{"No":1}},{"id":"REF","fields":{"Ref":1}},{"loop":"B","segments":[{"id":"SV","fields":{"Code":1}},{"id":"REF","fields":{"Ref":1}}]}]},
              {"id":"REF","fixed":{"2":"T"},"fields":{"Tail":1}}]}
            """;
        const string body = "REF*h~LX*1~REF*a~SV*x~REF*b~SV*y~LX*2~SV*z~REF*t*T~";
        var text = Make.IsaStart + "000000042*0*T*:~GS*XX*A*B*20261201*0930*1*X*005010~ST*1*0001~" + body + "SE*11*0001~GE*1*1~IEA*1*000000042~";
        // The last REF also fits into B, so the qualifier of the map entry decides nothing there. B takes it and reports the qualifier.
        var (data, issues) = Parse(text, map);
        Assert.Equal("""{"Head":"h","Tail":null,"A":[{"No":"1","Ref":"a","B":[{"Code":"x","Ref":"b"},{"Code":"y","Ref":null}]},{"No":"2","Ref":null,"B":[{"Code":"z","Ref":"t"}]}]}""", JsonSerializer.Serialize(data));
        Assert.Equal("2", Make.Column(issues, "Element"));
        // With a qualifier in the inner loop, each segment finds its own place.
        (data, issues) = Parse(text.Replace("REF*b", "REF*b*S"), map.Replace("""{"id":"SV","fields":{"Code":1}},{"id":"REF",""", """{"id":"SV","fields":{"Code":1}},{"id":"REF","fixed":{"2":"S"},"""));
        Assert.Empty(issues.Rows);
        Assert.Equal("t", data.GetProperty("Tail").GetString());
    }

    [Theory]
    [InlineData("[]", null)]
    [InlineData("{", "not valid JSON. See line 1")]
    [InlineData("{}", "needs 'transaction'")]
    [InlineData("""{"transaction":"850"}""", "needs 'segments'")]
    [InlineData("""{"transaction":"850","segments":[]}""", "needs 'segments'")]
    [InlineData("""{"transaction":"850","segment":[]}""", "has 'segment', which is unknown")]
    [InlineData("""{"transaction":"850","segments":[{"fields":{}}]}""", "at segments[0] needs 'id' or 'loop'")]
    [InlineData("""{"transaction":"850","segments":[{"id":"ST"}]}""", "contains ST")]
    [InlineData("""{"transaction":"850","segments":[{"id":"beg"}]}""", "not a segment identifier")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","fields":{"A":0}}]}""", "position that is not valid")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","fields":{"A":1.5e3}}]}""", "position that is not valid")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","fields":{"A":1,"B":"1.1"}}]}""", "same position twice")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","fixed":{"1":""}}]}""", "texts that are not empty")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","fields":{"key":1}}]}""", "'key', which is reserved")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","fields":{"A":1}},{"id":"REF","fields":{"a":1}}]}""", "'a', which is reserved or occurs twice")]
    [InlineData("""{"transaction":"850","segments":[{"loop":"L","segments":[{"loop":"M","segments":[{"id":"REF"}]}]}]}""", "The first entry must be the segment")]
    [InlineData("""{"transaction":"850","segments":[{"loop":"850","segments":[{"id":"REF"}]}]}""", "'850' for two loops")]
    [InlineData("""{"transaction":"850","segments":[{"id":"BEG","required":1}]}""", "true or false in 'required'")]
    public void AMistakeInAMapIsExplained(string map, string? message)
    {
        if (message is null) Assert.Empty(EdiMap.Parse(map, EdiFormat.X12));
        else Assert.Contains(message, Assert.Throws<ArgumentException>(() => EdiMap.Parse(map, EdiFormat.X12)).Message);
    }

    [Fact]
    public void DeepMapsAreRefused()
    {
        var map = """{"id":"REF"}""";
        for (int depth = 0; depth < 20; depth++) map = $$"""{"loop":"L{{depth}}","segments":[{"id":"REF"},{{map}}]}""";
        Assert.Contains("inside each other", Assert.Throws<ArgumentException>(() => EdiMap.Parse($$"""{"transaction":"1","segments":[{{map}}]}""", EdiFormat.X12)).Message);
    }

    [Fact]
    public void BuildReversesParseWithTheSameMap()
    {
        foreach (var (text, map, format) in new[] { (Make.X12.Replace("N1*ST*Test Warehouse~\r\nN1*BY*Test Office~", "N1*BY*Test Office~\r\nN1*ST*Test Warehouse~"), Make.X12Map, EdiFormat.X12), (Make.Edifact, Make.EdifactMap, EdiFormat.Edifact) })
        {
            var json = (string)Make.Run(format == EdiFormat.X12 ? new ParseX12 { Text = text, Map = map } : new ParseEdifact { Text = text, Map = map })["Json"];
            Assert.Contains("\"data\"", json);
            Assert.Equal(text, Make.Run(format == EdiFormat.X12 ? new BuildX12 { Json = json, Map = map } : new BuildEdifact { Json = json, Map = map })["Output"]);
        }
    }

    [Fact]
    public void TablesOfAMapBuildANewInterchange()
    {
        var tables = Make.Run<DataSet>(new ParseX12 { Text = Make.X12, Map = Make.X12Map }, output => { });
        Assert.Null(tables);
        var parse = new ParseX12 { Text = Make.X12, Map = Make.X12Map };
        tables = Make.Run<DataSet>(parse, output => parse.Tables = output);
        Assert.Equal(["Orders", "Lines", "Descriptions"], tables.Tables.Cast<DataTable>().Select(one => one.TableName));
        Assert.Equal("PO-1001|PO-1002", Make.Column(tables.Tables["Orders"]!, "OrderNumber"));
        Assert.Equal("42/0001|42/0002", Make.Column(tables.Tables["Orders"]!, "Reference"));
        Assert.Equal("1|1|6", Make.Column(tables.Tables["Lines"]!, "ParentKey"));
        var output = (string)Make.Run(new BuildX12
        {
            Tables = new System.Activities.InArgument<DataSet>(_ => tables), Map = Make.X12Map, ControlNumber = "43", Timestamp = Time,
            Header = "ISA*00**00**ZZ*TESTCO*ZZ*NORTHWIND***^*00501**0*T*:~\nGS*PO*TESTCO*NORTHWIND****X*005010~\n"
        })["Output"];
        Assert.StartsWith("ISA*00*          *00*          *ZZ*TESTCO         *ZZ*NORTHWIND      *261202*0805*^*00501*000000043*0*T*:~\nGS*PO*TESTCO*NORTHWIND*20261202*0805*43*X*005010~\nST*850*0001~\nBEG*00*NE*PO-1001**20261201~\nN1*BY*Test Office~\nN1*ST*Test Warehouse~\nPO1*1*5*EA*12.50**VN*A-1~\nPID*F****Blue cup~\n", output);
        Assert.EndsWith("SE*4*0002~\nGE*2*43~\nIEA*1*000000043~\n", output);
        Make.Read(output);
    }

    [Fact]
    public void JsonOfAMapBuildsANewEdifactInterchange()
    {
        const string data = """[{"OrderNumber":"PO+1","Note":null,"Lines":[{"Line":1,"Sku":"A","Quantity":2.50},{"Line":2,"Sku":"B"}]},{"OrderNumber":"PO-2"}]""";
        var output = (string)Make.Run(new BuildEdifact
        {
            Json = data, Map = Make.EdifactMap, ControlNumber = "REF9", Timestamp = Time, Header = "UNB+UNOC:3+TESTCO:14+NORTHWIND:14+x+y+++++1'"
        })["Output"];
        Assert.Equal("UNB+UNOC:3+TESTCO:14+NORTHWIND:14+261202:0805+REF9+++++1'UNH+1+ORDERS:D:96A:UN'BGM+220+PO?+1+9'LIN+1++A:SA'QTY+21:2.50'LIN+2++B:SA'UNT+6+1'"
            + "UNH+2+ORDERS:D:96A:UN'BGM+220+PO-2+9'UNT+3+2'UNZ+2+REF9'", output);
        // Syntax version 4 and groups.
        output = (string)Make.Run(new BuildEdifact
        {
            Json = """{"OrderNumber":"1"}""", Map = Make.EdifactMap, ControlNumber = "7", Timestamp = Time, Header = "UNA:+.? '\r\nUNB+UNOC:4+A+B+x+y'\r\nUNG+ORDERS+A+B+x+y+UN+D:96A'\r\n"
        })["Output"];
        Assert.Contains("\r\nUNB+UNOC:4+A+B+20261202:0805+7'\r\nUNG+ORDERS+A+B+20261202:0805+7+UN+D:96A'\r\n", output);
        Assert.EndsWith("UNE+1+7'\r\nUNZ+1+7'\r\n", output);
    }

    [Theory]
    [InlineData("""{"OrderNumber":true}""", "Orders.OrderNumber must be a text or a number")]
    [InlineData("""{"OrderNumber":1e5}""", "exponent")]
    [InlineData("""{"Ordernumber":"secret"}""", "has 'Ordernumber', which the map does not have")]
    [InlineData("""{"OrderNumber":"1","OrderNumber":"2"}""", "twice")]
    [InlineData("""{"OrderNumber":"1"}""", "Orders needs at least one Lines.")]
    [InlineData("""{"OrderNumber":"1","Lines":[{"Line":[]}]}""", "Orders.Lines[0].Line must be")]
    [InlineData("""{"OrderNumber":"1","Lines":{}}""", "Orders.Lines must be an array")]
    [InlineData("""{"OrderNumber":"secret*","Lines":[{}]}""", "Segment 4 (BEG), element 3: The value contains a delimiter")]
    [InlineData("""{"OrderNumber":"secret\ud800","Lines":[{}]}""", "half of a character")]
    [InlineData("[]", "no transaction to write")]
    [InlineData("{", "not valid. See line 1")]
    public void AWrongValueIsNamedByItsPath(string json, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => Make.Run(new BuildX12
        {
            Json = json, Map = Make.X12Map, ControlNumber = "1", Header = "ISA*00**00**ZZ*A*ZZ*B***^*00501**0*T*:~GS*PO*A*B****X*005010~"
        }));
        Assert.Contains(message, error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public void WrongTablesAreExplained()
    {
        static string Error(Action<DataSet> change)
        {
            var tables = new DataSet();
            tables.Tables.Add(new DataTable("Orders") { Columns = { "Key", "OrderNumber" } });
            tables.Tables["Orders"]!.Rows.Add("1", "PO");
            var lines = tables.Tables.Add("Lines");
            lines.Columns.Add("ParentKey");
            lines.Columns.Add("Price", typeof(object));
            lines.Rows.Add("1", 1.5);
            change(tables);
            return Assert.Throws<InvalidDataException>(() => DocumentTables.Read(tables, EdiMap.Parse(Make.X12Map, EdiFormat.X12)[0])).Message;
        }
        Assert.Contains("Row 1 of the table Lines has a ParentKey", Error(one => one.Tables["Lines"]!.Rows[0][0] = "2"));
        Assert.Contains("not a text or a number", Error(one => one.Tables["Lines"]!.Rows[0][1] = DateTime.Now));
        Assert.Contains("not a text or a number", Error(one => one.Tables["Lines"]!.Rows[0][1] = double.NaN));
        Assert.Contains("Row 2 of the table Orders has no Key, or a Key that occurs twice", Error(one => one.Tables["Orders"]!.Rows.Add("1", "x")));
        Assert.Contains("the column Extra, which the map does not have", Error(one => one.Tables["Orders"]!.Columns.Add("Extra")));
        Assert.Contains("has no table Orders", Error(one => one.Tables.Remove("Orders")));
    }

    [Fact]
    public void SeveralMapsAndTheThirdElementOfStSelectTheTransaction()
    {
        var maps = EdiMap.Parse("""[{"transaction":"837","name":"P","implementation":"V1","segments":[{"id":"REF"}]},{"transaction":"837","name":"I","implementation":"V2","segments":[{"id":"REF"}]}]""", EdiFormat.X12);
        Assert.Equal([false, true], maps.Select(one => one.Matches(EdiFormat.X12, new Segment("ST", "837", "0001", "V2"))));
        var issues = (DataTable)Make.Run(new ParseX12 { Text = Make.X12, Map = Make.X12Map.Replace("850", "855"), FailOnIssues = false })["Issues"];
        Assert.Equal("Map has no map for this transaction type.|Map has no map for this transaction type.", Make.Column(issues, "Message"));
    }

    private static string Body(string segments) =>
        Make.IsaStart + $"000000042*0*T*:~GS*XX*A*B*20261201*0930*1*X*005010~ST*1*0001~{segments}SE*{segments.Count(one => one == '~') + 2}*0001~GE*1*1~IEA*1*000000042~";

    private const string PartyMap = """
        {"transaction":"1","ignoreUnmapped":true,"segments":[
          {"loop":"Buyer","segments":[{"id":"N1","fixed":{"1":"BY"},"fields":{"Name":2}},{"id":"N3","fields":{"Address":1}},{"loop":"Contacts","segments":[{"id":"PER","fields":{"Phone":1}}]}]},
          {"loop":"Seller","segments":[{"id":"N1","fixed":{"1":"SE"},"fields":{"SellerName":2}},{"id":"N3","fields":{"SellerAddress":1}}]},
          {"id":"CTT","fields":{"Count":1}}]}
        """;

    [Fact]
    public void SegmentsOfAnIgnoredLoopDoNotMoveIntoTheLoopBeforeIt()
    {
        const string body = "N1*BY*Office~PER*1~N1*ST*Warehouse~N3*Dock Road 5~PER*2~N3*Gate 6~N1*SE*Shop~N3*Main Street 1~N1*BY*Branch~N3*Side Street 2~N1*ZZ~PER*3~CTT*4~";
        var (data, issues) = Parse(Body(body), PartyMap);
        Assert.Empty(issues.Rows);
        Assert.Equal("""{"Count":"4","Buyer":[{"Name":"Office","Address":null,"Contacts":[{"Phone":"1"}]},{"Name":"Branch","Address":"Side Street 2","Contacts":[]}],"Seller":[{"SellerName":"Shop","SellerAddress":"Main Street 1"}]}""",
            JsonSerializer.Serialize(data));
        // Without ignoreUnmapped every segment of the unknown loop is an issue.
        (_, issues) = Parse(Body(body), PartyMap.Replace("\"ignoreUnmapped\":true,", ""));
        Assert.Equal("6|7|8|9|14|15", Make.Column(issues, "Segment"));
    }

    [Fact]
    public void AnIgnoredLevelBetweenLoopsWithTheSameIdentifierKeepsTheInnerOnes()
    {
        const string map = """
            {"transaction":"1","ignoreUnmapped":true,"segments":[{"loop":"Shipments","segments":[{"id":"HL","fixed":{"3":"S"},"fields":{"S":1}},{"id":"REF","fields":{"ShipmentRef":1}},
              {"loop":"Orders","segments":[{"id":"HL","fixed":{"3":"O"},"fields":{"O":1}},{"id":"PRF","fields":{"Number":1}},
                {"loop":"Items","segments":[{"id":"HL","fixed":{"3":"I"},"fields":{"I":1}},{"id":"LIN","fields":{"Sku":1}}]}]}]}]}
            """;
        var (data, _) = Parse(Body("HL*1**S~HL*2*1*O~HL*3*2*T~REF*carton~PRF*wrong~HL*4*3*I~LIN*A~HL*5*2*T~LIN*wrong~HL*6*5*I~LIN*B~HL*7*1*O~PRF*P2~"), map);
        Assert.Equal("""[{"S":"1","ShipmentRef":null,"Orders":[{"O":"2","Number":null,"Items":[{"I":"4","Sku":"A"},{"I":"6","Sku":"B"}]},{"O":"7","Number":"P2","Items":[]}]}]""",
            JsonSerializer.Serialize(data.GetProperty("Shipments")));
    }

    [Theory]
    [InlineData("""{"id":"UNS","fixed":{"1":"S"}}""", "UNS+S'")]
    [InlineData("""{"id":"NAD","fixed":{"1":"BY"},"fields":{"Buyer":2}}""", "NAD+BY'")]
    [InlineData("""{"id":"UNS"}""", "UNS'")]
    [InlineData("""{"id":"UNS","required":true}""", "UNS'")]
    [InlineData("""{"loop":"L","segments":[{"id":"NAD","fields":{"Buyer":2}}]}""", "NAD+'")]
    public void ASegmentWithoutAFieldIsNotLostWithoutAnIssue(string entry, string segment)
    {
        var text = $"UNB+UNOC:3+A+B+261201:0930+1'UNH+1+X:D:1:UN'BGM+7'{segment}UNT+4+1'UNZ+1+1'";
        var map = $$$"""{"transaction":"X","segments":[{"id":"BGM","fields":{"No":1}},{{{entry}}}]}""";
        Assert.Contains($"Segment 4 ({segment[..3]}): The data has no trace of this segment", Assert.Throws<InvalidDataException>(() => Make.Run(new ParseEdifact { Text = text, Map = map })).Message);
        Assert.Empty(Parse(text, map.Replace("\"X\",", "\"X\",\"ignoreUnmapped\":true,"), EdiFormat.Edifact).Issues.Rows);
        if (!entry.Contains("fixed")) return;
        map = map.Replace(entry, entry.Replace("\"fixed\"", "\"required\":true,\"fixed\""));
        var json = (string)Make.Run(new ParseEdifact { Text = text, Map = map })["Json"];
        Assert.Equal(text, Make.Run(new BuildEdifact { Json = json, Map = map })["Output"]);
    }
}
