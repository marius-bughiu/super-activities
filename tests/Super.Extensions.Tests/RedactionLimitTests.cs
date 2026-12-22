using System.Data;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Super.Extensions.Tests;

public sealed class RedactionLimitTests(ITestOutputHelper output)
{
    [Fact]
    public void TenThousandRows_ReadsOnlyTheSchema_WithinTheWarmCallBudget()
    {
        using var table = new DataTable();
        table.Columns.Add("Amount", typeof(int));
        table.Columns.Add("Note", typeof(string));
        for (int i = 0; i < 10_000; i++)
            table.Rows.Add(i, "withheld cell");

        const string shape = "DataTable(rows: 10000; columns: Amount:Int32, Note:String)";
        var redaction = ValueRedaction.Default;
        Assert.Equal(shape, redaction.Format(table));
        Assert.Equal(shape, redaction.Serialize(table));

        // Exclude fixture creation and first-use costs. Averaging tolerates occasional GC and scheduling delays.
        const int repeats = 100;
        string? text = null;
        var elapsed = Stopwatch.StartNew();
        for (int i = 0; i < repeats; i++)
            text = redaction.Format(table);
        elapsed.Stop();
        Assert.Equal(shape, text);
        double mean = elapsed.Elapsed.TotalMilliseconds / repeats;
        output.WriteLine($"Warm mean across {repeats} calls: {mean:F4} ms");
        Assert.InRange(mean, 0, 5);
    }

    [Fact]
    public void Schema_BoundsEntriesAndNames_EvenWithALargeOutputLimit()
    {
        using var table = new DataTable();
        table.Columns.Add(new string('x', 129));
        for (int i = 1; i < 65; i++)
            table.Columns.Add($"C{i}");
        var row = table.Rows.Add();
        using var set = new DataSet();
        set.Tables.Add(new string('y', 129));
        for (int i = 1; i < 65; i++)
            set.Tables.Add($"T{i}");

        var redaction = new ValueRedaction(maxLength: int.MaxValue);
        foreach (object value in new object[] { table, row, set })
        {
            string text = redaction.Serialize(value);
            Assert.True(text.Length <= 1024);
            Assert.Contains("[truncated]", text);
            Assert.DoesNotContain(new string('x', 8), text);
            Assert.DoesNotContain(new string('y', 8), text);
            Assert.DoesNotContain("C64:", text);
            Assert.DoesNotContain("T64(", text);
        }
    }

    [Fact]
    public void NestedSchemas_KeepTheFixedBudgetAfterTokenExpansion()
    {
        using var table = new DataTable();
        using var set = new DataSet();
        for (int i = 0; i < 32; i++)
        {
            table.Columns.Add($"Item{i}");
            set.Tables.Add($"Table{i}");
        }
        var row = table.Rows.Add();
        var policy = NumberedSchemaPolicy("hmac");

        string text = policy.Serialize(new { Table = table, Row = row, Set = set });

        Assert.Equal("""{"Table":"[truncated]","Row":"[truncated]","Set":"[truncated]"}""", text);
        Assert.Equal("""["[truncated]"]""", policy.Serialize(new JsonArray(JsonValue.Create(row))));
        Assert.Equal("""{"[truncated]":"[redacted]"}""", policy.Serialize(new Dictionary<object, string> { [table] = "value" }));

        // A caller-supplied string with identical content has the ordinary output budget.
        string plain = ValueRedaction.Default.Format(table);
        using var mixed = JsonDocument.Parse(policy.Serialize(new { Table = table, Text = plain }));
        Assert.Equal("[truncated]", mixed.RootElement.GetProperty("Table").GetString());
        Assert.True(mixed.RootElement.GetProperty("Text").GetString()!.Length > 1024);
    }

    [Fact]
    public void NestedSchemas_TokenizeOnceAndPreserveDropMode()
    {
        using var table = new DataTable();
        table.Columns.Add("Item1");
        var row = table.Rows.Add();
        var policy = NumberedSchemaPolicy("hmac");
        string text = policy.Serialize(new { Row = row });

        Assert.Contains("Item[hmac:", text);
        Assert.Same(text, policy.Redact(text));
        Assert.Equal(1, policy.Counts["regex-1"]);
        Assert.Equal("""{"Row":null}""", NumberedSchemaPolicy("drop").Serialize(new { Row = row }));
    }

    private static ValueRedaction NumberedSchemaPolicy(string mode)
    {
        using var key = new System.Net.NetworkCredential("", Convert.ToBase64String(new byte[32])).SecurePassword;
        return ValueRedaction.FromSettings(new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = $$"""{"mode":"{{mode}}","patterns":["[0-9]+"]}""",
            [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Test",
            [SuperExtensionsSettingKeys.MaxValueLength] = "16384"
        }, credentials: new() { ["Test"] = key }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(64)]
    [InlineData(1024)]
    [InlineData(10000)]
    public void Schema_RespectsOutputLength_WithoutSplittingAName(int limit)
    {
        using var table = new DataTable();
        for (int i = 0; i < 24; i++)
            table.Columns.Add(new string('z', 100) + i);
        string text = new ValueRedaction(maxLength: limit).Format(table);
        Assert.True(text.Length <= Math.Min(limit, 1024));
        if (limit >= "[truncated]".Length)
            Assert.Contains("[truncated]", text);
        if (limit < 100)
            Assert.DoesNotContain('z', text);
    }

    [Fact]
    public void Json_RejectsOversizeTextAndTokens_EvenWithALargeOutputLimit()
    {
        var redaction = new ValueRedaction(maxLength: int.MaxValue);
        string longText = new('a', 1_000_001);
        string json = "[\"" + longText + "\"]";
        using var document = JsonDocument.Parse(json);
        Assert.Equal("[unformattable:String]", redaction.Format(json));
        Assert.Equal("[unformattable:JsonElement]", redaction.Serialize(document.RootElement));
        Assert.Equal("[unformattable:JValue]", redaction.Format(new JValue(new string('a', 4_000_000))));
        Assert.Equal("[\"[truncated]\"]", redaction.Serialize(new JsonArray(longText)));
    }

    [Fact]
    public void Json_RejectsObjectsTooWideToInspectForLabels()
    {
        var obj = new JsonObject { ["Value"] = "withheld" };
        for (int i = 0; i < 10_000; i++)
            obj.Add($"N{i}", null);
        Assert.Equal("\"[unformattable:JsonObject]\"", ValueRedaction.Default.Serialize(obj));
    }

    [Fact]
    public void Json_RejectsAContainerPastLevel64_AndStillAllowsTheBoundary()
    {
        const string body = "\"note\"";
        string boundary = new string('[', 64) + body + new string(']', 64);
        Assert.Equal(boundary, ValueRedaction.Default.Format(boundary));
        string tooDeep = "[" + boundary + "]";
        Assert.Equal("[unformattable:String]", ValueRedaction.Default.Format(tooDeep));
        JsonNode node = JsonValue.Create("note")!;
        for (int i = 0; i < 65; i++)
            node = new JsonArray(node);
        Assert.DoesNotContain("note", ValueRedaction.Default.Serialize(node));
    }
}
