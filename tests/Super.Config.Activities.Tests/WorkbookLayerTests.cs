using System.IO.Compression;
using System.Text;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class WorkbookLayerTests
{
    private const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Workbook = "xl/workbook.xml";
    private const string Relationships = "xl/_rels/workbook.xml.rels";
    private const string Worksheet = "xl/worksheets/input0.xml";
    private const string Header = "<row><c t='str'><v>Name</v></c><c t='str'><v>Value</v></c></row>";
    private const string Entry = "<row><c t='str'><v>Order.Id</v></c><c><v>42</v></c></row>";

    [Fact]
    public void ReadsNamedSheetsByRelationshipAndKeepsSparseColumnsAligned()
    {
        var files = Parts(
            ("Notes", "<row><c t='str'><v>Ignored</v></c></row>"),
            ("settings", """
                <row r="1"><c r="A1" s="1"/></row>
                <row r="3"><c r="C3" t="s"><v>0</v></c><c r="AA3" t="s"><v>1</v></c></row>
                <row r="8"><c r="C8" t="s"><v>2</v></c><c r="AA8" t="inlineStr"><is>
                    <r><t> Order.</t></r><r><t>Title </t></r></is></c></row>
                <row r="20"><c r="AA20" t="str"><v>Optional</v></c></row>
                <row r="1000"/>
                """),
            ("Constants", Header + Entry + """
                <row><c t="str"><v>Flag</v></c><c t="b"><v>1</v></c></row>
                <row><c t="str"><v>Disabled</v></c><c t="b"><v>false</v></c></row>
                <row><c t="str"><v>Amount</v></c><c t="n"><v>-1.20E+2</v></c></row>
                """),
            ("Assets", Header.Replace("Value", "Asset") + """
                <row><c t="str"><v>Robot_Credential</v></c>
                <c t="inlineStr"><is><t> Order login </t></is></c></row>
                """));
        AddStrings(files, """
            <si><t>Value</t></si><si><t>Name</t></si>
            <si><r><t xml:space="preserve">  A </t></r><r><t>&amp; B </t></r><rPh><t>Ignored</t></rPh></si>
            """);
        using var workbook = Archive(files);
        var values = WorkbookLayer.Read(workbook);
        Assert.True(workbook.CanRead);
        Assert.Equal(7, values.Count);
        Assert.Equal("  A & B ", values["Order.Title"]);
        Assert.Equal("", values["Optional"]);
        Assert.Equal("42", values["Order.Id"]);
        Assert.Equal("true", values["Flag"]);
        Assert.Equal("false", values["Disabled"]);
        Assert.Equal("-1.20E+2", values["Amount"]);
        Assert.Equal("asset:Order login", values["Robot_Credential"]);
        Assert.False(values.ContainsKey("order.id"));
    }

    [Fact]
    public void AcceptsTheValueAliasAndAnEmptyAssetsTable()
    {
        using var empty = Archive(Parts(("Assets", Header)));
        Assert.Empty(WorkbookLayer.Read(empty));
        using var populated = Archive(Parts(("Assets", Header + Entry)));
        Assert.Equal("asset:42", WorkbookLayer.Read(populated)["Order.Id"]);
    }

    [Theory]
    [InlineData("First_x000D_&#10;Second", "First\r\nSecond")]
    [InlineData("A&amp;B_x000d__x000A_C", "A&B\r\nC")]
    [InlineData("_x005F_x0041_", "_x0041_")]
    [InlineData("_x005f_x005F_x005F_x0041_", "_x005F_x0041_")]
    [InlineData("_x0041__x005F_x0042__x0043_", "A_x0042_C")]
    [InlineData("_xD83D__xDE42_", "\U0001F642")]
    [InlineData("_x00G1_ _x00000041_ _x000", "_x00G1_ _x00000041_ _x000")]
    public void SpreadsheetEscapesRoundTripOnceInAllStringCellTypes(string encoded, string expected)
    {
        var files = Parts(("Settings", Header + $"""
            <row><c t="str"><v>Shared</v></c><c t="s"><v>0</v></c></row>
            <row><c t="str"><v>Inline</v></c><c t="inlineStr"><is><t>{encoded}</t></is></c></row>
            <row><c t="str"><v>Direct</v></c><c t="str"><v>{encoded}</v></c></row>
            """));
        AddStrings(files, $"<si><t>{encoded}</t></si>");
        using var workbook = Archive(files);
        var values = WorkbookLayer.Read(workbook);
        Assert.Equal(expected, values["Shared"]);
        Assert.Equal(expected, values["Inline"]);
        Assert.Equal(expected, values["Direct"]);
    }

    [Fact]
    public void RichTextDecodesEachRunBeforeCombiningAndValidatingCells()
    {
        var files = Parts(("Assets", Header + """
            <row><c t="s"><v>0</v></c><c t="inlineStr"><is>
              <r><t>Order_x0020__x00</t></r><r><t>41_</t></r>
            </is></c></row>
            """));
        AddStrings(files, "<si><r><t>Order_x002E_</t></r><r><t>Id</t></r></si>");
        using var workbook = Archive(files);
        Assert.Equal("asset:Order _x0041_", WorkbookLayer.Read(workbook)["Order.Id"]);

        Reject(Parts(("Settings", Header + Entry + Entry.Replace("Order.Id", "Order_x002E_Id"))));
        Reject(Parts(("Assets", Header + "<row><c t='str'><v>Order.Id</v></c><c t='str'><v>A_x000D_B</v></c></row>")));
    }

    [Fact]
    public void CellLimitStillAppliesToEncodedTextAcrossRichTextRuns()
    {
        var files = Parts(("Settings", Header + Entry));
        AddStrings(files, $"<si><r><t>{new string('a', 32761)}</t></r><r><t>_x000D_</t></r></si>");
        Reject(files);
    }

    [Fact]
    public void DuplicateKeysAcrossSheetsAreAmbiguousEvenWithDifferentCase()
    {
        Reject(Parts(("Settings", Header + Entry), ("Constants", Header + Entry.Replace("Order.Id", "order.id"))));
        Reject(Parts(("Settings", Header + Entry + Entry)));
        Reject(Parts(("Settings", Header), ("SETTINGS", Header)));
        Reject(Parts(("Unrelated", Header + Entry)));
    }

    [Theory]
    [InlineData("Settings", "")]
    [InlineData("Constants", Entry)]
    [InlineData("Assets", "<row><c t='str'><v>Name</v></c><c t='str'><v>Value</v></c><c t='str'><v>Asset</v></c></row>")]
    [InlineData("Settings", "<row><c t='str'><v>Name</v></c><c t='str'><v>NAME</v></c></row>")]
    [InlineData("Assets", Header + "<row><c t='str'><v>Key</v></c></row>")]
    [InlineData("Assets", Header + "<row><c t='str'><v>Key</v></c><c t='str'><v>asset:Private</v></c></row>")]
    [InlineData("Settings", Header + "<row><c r='B2'><v>1</v></c></row>")]
    [InlineData("Settings", Header + "<row><c t='str'><v>Private Key</v></c></row>")]
    [InlineData("Settings", Header + "<row><c r='A2'/><c r='A2'/></row>")]
    [InlineData("Settings", Header + "<row><c r='A3'/></row>")]
    [InlineData("Settings", Header + "<row><c r='XFE2'/></row>")]
    [InlineData("Settings", Header + "<row r='1'/>")]
    public void RejectsAmbiguousOrMalformedTables(string name, string rows) => Reject(Parts((name, rows)));

    [Theory]
    [InlineData("<c><f>Private</f><v>3</v></c>")]
    [InlineData("<c t='e'><v>#REF!</v></c>")]
    [InlineData("<c t='s'><v>1</v></c>")]
    [InlineData("<c t='b'><v>2</v></c>")]
    [InlineData("<c t='n'><v>NaN</v></c>")]
    [InlineData("<c><v>Private</v></c>")]
    [InlineData("<c t='str'><v>one</v><v>two</v></c>")]
    [InlineData("<c t='str'><v>Private_x0000_</v></c>")]
    [InlineData("<c t='inlineStr'><is><t>Private_xD800_</t></is></c>")]
    [InlineData("<c t='inlineStr'><is><r><t>_xDC00_</t></r></is></c>")]
    [InlineData("<c t='inlineStr'><is><r><t><bad/></t></r></is></c>")]
    [InlineData("<c t='inlineStr'><is><t>one</t></is><v>two</v></c>")]
    public void RejectsUnsupportedAndAmbiguousValues(string cell) =>
        Reject(Parts(("Settings", Header + "<row><c t='str'><v>Key</v></c>" + cell + "</row>")));

    [Fact]
    public void RejectsDtdsExternalLinksAndAmbiguousPartsWithoutEchoingInput()
    {
        var files = Parts(("Settings", Header + Entry));
        string workbook = files[Workbook], links = files[Relationships], sheet = files[Worksheet];
        Reject(new(files) { [Workbook] = "<!DOCTYPE workbook SYSTEM 'file:///Private'>" + workbook });
        Reject(new(files) { [Worksheet] = sheet.Replace("<sheetData>", "<mergeCells><mergeCell ref='A1:B1'/></mergeCells><sheetData>") });
        Reject(new(files) { [Relationships] = links.Replace("Target=", "TargetMode='External' Target=") });
        Reject(new(files) { [Relationships] = links.Replace("worksheets/input0.xml", "https://Private/remote") });
        Reject(new(files) { [Relationships] = links.Replace("worksheets/input0.xml", "../Private.xml") });
        Reject(new(files) { [Workbook] = workbook.Replace("r:id='id0'", "r:id='Private'") });
        Reject(new(files) { ["xl/WORKBOOK.xml"] = workbook });
        Reject(new(files) { ["../Private"] = "" });
        Reject(new(files) { [Worksheet] = "<Private>" });
    }

    [Fact]
    public void BoundsArchiveExpansionXmlStructureAndSharedStringReuse()
    {
        using var invalid = new MemoryStream(Encoding.UTF8.GetBytes("Private"));
        AssertRejected(invalid);
        using var tooLarge = new MemoryStream(new byte[2 * 1024 * 1024 + 1]);
        AssertRejected(tooLarge);
        var files = Parts(("Settings", Header + Entry));
        Reject(new(files) { ["xl/oversize"] = new string('x', 8 * 1024 * 1024) });
        Reject(new(files) { [Worksheet] = files[Worksheet].Replace("<sheetData>",
            string.Concat(Enumerable.Repeat("<a>", 35)) + string.Concat(Enumerable.Repeat("</a>", 35)) + "<sheetData>") });
        Reject(Parts(("Settings", Header + string.Concat(Enumerable.Repeat("<row/>", 16384)))));
        var entries = Enumerable.Range(1, 33).Select(i =>
            $"<row><c t='str'><v>Key{i}</v></c><c t='s'><v>0</v></c></row>");
        var repeated = Parts(("Settings", Header + string.Concat(entries)));
        AddStrings(repeated, $"<si><t>{new string('x', 32767)}</t></si>");
        Reject(repeated);
    }

    private static void Reject(Dictionary<string, string> files)
    {
        using var workbook = Archive(files);
        AssertRejected(workbook);
    }

    private static void AssertRejected(Stream input)
    {
        var error = Assert.Throws<FormatException>(() => WorkbookLayer.Read(input));
        Assert.Equal("Invalid or unsupported configuration workbook.", error.Message);
        Assert.Null(error.InnerException);
    }

    private static Dictionary<string, string> Parts(params (string Name, string Rows)[] sheets)
    {
        var files = new Dictionary<string, string>();
        var workbook = new StringBuilder($"<workbook xmlns='{Sheet}' xmlns:r='{Office}'><sheets>");
        var links = new StringBuilder($"<Relationships xmlns='{Package}'>");
        for (int i = 0; i < sheets.Length; i++)
        {
            workbook.Append($"<sheet name='{sheets[i].Name}' r:id='id{i}'/>");
            string path = $"worksheets/input{i}.xml";
            string target = i % 2 == 0 ? path : "/xl/" + path;
            links.Append($"<Relationship Id='id{i}' Type='{Office}/worksheet' Target='{target}'/>");
            files.Add("xl/" + path, $"<worksheet xmlns='{Sheet}'><sheetData>{sheets[i].Rows}</sheetData></worksheet>");
        }
        files.Add(Workbook, workbook.Append("</sheets></workbook>").ToString());
        files.Add(Relationships, links.Append("</Relationships>").ToString());
        return files;
    }

    private static void AddStrings(Dictionary<string, string> files, string strings)
    {
        files.Add("xl/sharedStrings.xml", $"<sst xmlns='{Sheet}'>{strings}</sst>");
        files[Relationships] = files[Relationships].Replace("</Relationships>",
            $"<Relationship Id='strings' Type='{Office}/sharedStrings' Target='sharedStrings.xml'/></Relationships>");
    }

    private static MemoryStream Archive(Dictionary<string, string> files)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, value) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(value);
            }
        memory.Position = 0;
        return memory;
    }
}
