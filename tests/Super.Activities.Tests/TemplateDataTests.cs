using System.Activities;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Specialized;
using System.Data;
using System.Dynamic;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Activities.Tests.TemplateRun;

namespace Super.Activities.Tests;

/// <summary>What a template can read and how values become text.</summary>
public sealed class TemplateDataTests
{
    private const string Rows = "{{#each Rows}}{{[Order Id]}}={{Amount:N2}} {{Note}};{{/each}}";
    private const string Expected = "A-1=1,234.50 &lt;b&gt;;A-2=7.00 ;";

    [Fact]
    public void ReadsATable()
    {
        var table = Orders();
        table.Rows.Add("A-3", 1m, "deleted");
        table.AcceptChanges();
        table.Rows[2].Delete();
        Assert.Equal(Expected, Render(Rows, new Dictionary<string, object> { ["Rows"] = table }));
        Assert.Equal("A-2 2", Render("{{1.[Order Id]}}{{#each this}}{{#if @last}} {{@number}}{{/if}}{{/each}}", table));
        Assert.Equal("A-1 A-2 ", Render("{{#each this}}{{[Order Id]}} {{/each}}", table.DefaultView));
        // A row is also a list of its columns.
        Assert.Equal("Order Id: A-2|Amount: 7|Note: |", Render("{{#each this}}{{@key}}: {{this}}|{{/each}}", table.Rows[1]));
        Assert.Equal("empty", Render("{{#each this}}x{{else}}empty{{/each}}", table.Clone()));
    }

    [Fact]
    public void ReadsJson()
    {
        var json = JObject.Parse("""{"Rows":[{"Order Id":"A-1","Amount":1234.5,"Note":"<b>"},{"Order Id":"A-2","Amount":7,"Note":null}],"Ok":true,"No":false,"Zero":0,"Empty":{}}""");
        Assert.Equal(Expected, Render(Rows, json));
        Assert.Equal("True7open", Render("{{Ok}}{{Rows.1.Amount}}{{#if No}}a{{else if Zero}}b{{else if Empty}}c{{else}}open{{/if}}", json));
        Assert.Equal("Rows Ok No Zero Empty ", Render("{{#each this}}{{@key}} {{/each}}", json));
        Assert.Equal("[]", Render("[{{Note}}]", json["Rows"]![1]));
    }

    [Fact]
    public void ReadsTheJsonOfDotNet()
    {
        const string text = """{"Rows":[{"Order Id":"A-1","Amount":1234.5,"Note":"<b>"},{"Order Id":"A-2","Amount":7,"Note":null}],"Ok":true,"No":false,"Zero":0,"Blank":"","Empty":{},"None":[],"Price":7.10,"Id":9007199254740993}""";
        // Each has its own type of JsonValue in some version of .NET.
        var built = new JsonObject
        {
            ["Rows"] = new JsonArray(new JsonObject { ["Order Id"] = "A-1", ["Amount"] = 1234.5m, ["Note"] = "<b>" }, new JsonObject { ["Order Id"] = "A-2", ["Amount"] = 7, ["Note"] = null }),
            ["Ok"] = true, ["No"] = false, ["Zero"] = 0, ["Blank"] = "", ["Empty"] = new JsonObject(), ["None"] = new JsonArray(), ["Price"] = 7.1, ["Id"] = 9007199254740993
        };
        Assert.All(new object[] { JObject.Parse(text), JsonNode.Parse(text)!, JsonSerializer.Deserialize<JsonNode>(text)!, built }, json =>
        {
            Assert.Equal(Expected, Render(Rows, json));
            Assert.Equal("True7 7.1 9007199254740993", Render("{{Ok}}{{Rows.1.Amount}} {{Price}} {{Id:D}}", json));
            Assert.Equal("yes", Render("{{#if Ok}}yes{{/if}}", json));
            foreach (var name in new[] { "No", "Zero", "Blank", "Empty", "None", "Rows.1.Note" })
                Assert.Equal("open", Render($"{{{{#if {name}}}}}paid{{{{else}}}}open{{{{/if}}}}", json));
        });
        Assert.Equal("Ada", Render("{{this}}", JsonValue.Create("Ada")));
        Assert.Contains($"reads a value of type {typeof(Private)}.", Failure(() => Render("{{Secret}}", new JsonObject { ["Secret"] = JsonValue.Create(new Private()) })));
    }

    [Fact]
    public void ReadsOtherDictionaries()
    {
        IDictionary<string, object?> dynamic = new ExpandoObject();
        dynamic["Name"] = "Ada";
        Assert.All(new object[] { dynamic, new Hashtable { ["Name"] = "Ada" }, new Dictionary<string, string> { ["Name"] = "Ada" }, new JObject { ["Name"] = "Ada" } },
            data => Assert.Equal("Ada", Render("{{Name}}", data)));
        // The dictionary decides whether the case of a name matters.
        Assert.Equal("Ada", Render("{{NAME}}", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Name"] = "Ada" }));
        Assert.Equal("1=one;", Render("{{#each this}}{{@key}}={{this}};{{/each}}", new Dictionary<int, string> { [1] = "one" }));
        Assert.Equal("child", Render("{{#each Child}}{{@key}}{{/each}}", new JsonObject { ["Child"] = new JsonObject { ["child"] = 1 } }));
    }

    // Their own order comes from hash codes, which differ in each process.
    [Fact]
    public void SortsDictionariesWithoutAnOrder()
    {
        var names = Enumerable.Range(0, 50).Select(number => $"k{number}").ToArray();
        var expected = string.Concat(names.Order(StringComparer.Ordinal));
        const string template = "{{#each this}}{{@key}}{{/each}}";
        Assert.Equal(expected, Render(template, new Hashtable(names.ToDictionary(name => name))));
        Assert.Equal(expected, Render(template, new ConcurrentDictionary<string, string>(names.ToDictionary(name => name))));
        Assert.Equal(expected, Render(template, names.ToFrozenDictionary(name => name)));
        var hybrid = new HybridDictionary();
        foreach (var name in names) hybrid[name] = name;
        Assert.Equal(expected, Render(template, hybrid));
        Assert.Equal(string.Concat(names), Render(template, names.ToDictionary(name => name)));
    }

    // The order of the dictionary would decide between two keys with the same text.
    [Fact]
    public void SortsKeysWithTheSameText()
    {
        var numbers = Enumerable.Range(0, 30).ToArray();
        var table = new Hashtable();
        foreach (var number in numbers)
        {
            table[$"{number}"] = "text";
            table[new JValue($"{number}")] = "JSON text";
            table[new JValue(number)] = "JSON number";
            table[number] = "number";
        }
        Assert.Equal(string.Concat(numbers.Select(number => $"{number}").Order(StringComparer.Ordinal).Select(name => $"{name} number, {name} JSON number, {name} JSON text, {name} text, ")),
            Render("{{#each this}}{{@key}} {{this}}, {{/each}}", table));

        // Two of them are in the same second, and the last ones belong to the next year.
        var start = new DateTime(2026, 4, 3, 8, 30, 15);
        Assert.All(new IDictionary[]
        {
            numbers.ToDictionary(number => start.AddMonths(number / 2).AddMilliseconds(number)),
            numbers.ToDictionary(number => new DateTimeOffset(start.AddMonths(number / 2).AddMilliseconds(number), TimeSpan.Zero)),
            numbers.ToDictionary(number => new DateOnly(2026, 4, 3).AddMonths(number)),
            numbers.ToDictionary(number => new TimeOnly(8, 30, 15).Add(TimeSpan.FromMilliseconds(number)))
        }, dates => Assert.Equal(string.Concat(numbers), Render("{{#each this}}{{this}}{{/each}}", new Hashtable(dates))));

        // The time zone of the computer is not a part of a local date.
        table.Clear();
        foreach (var number in numbers)
        {
            table[DateTime.SpecifyKind(start.AddDays(number), DateTimeKind.Local)] = "date";
            table[start.AddDays(number).ToString("O")] = "text";
        }
        Assert.Equal(string.Concat(numbers.Select(_ => "date text ")), Render("{{#each this}}{{this}} {{/each}}", table));
    }

    [Theory]
    [InlineData("{{Secret}}")]
    [InlineData("{{Secret.Text}}")]
    [InlineData("{{Secret.GetType}}")]
    [InlineData("{{#each Secret}}{{/each}}")]
    [InlineData("{{#if Secret}}yes{{/if}}")]
    [InlineData("{{#unless Secret}}no{{/unless}}")]
    [InlineData("{{#if Empty}}{{else if Secret}}yes{{/if}}")]
    public void NeverReadsAnObject(string template)
    {
        var data = new Dictionary<string, object> { ["Secret"] = new Private(), ["Empty"] = "" };
        foreach (var strict in new[] { true, false })
        {
            var message = Failure(() => Render(template, data, step => step.Strict = strict));
            Assert.Contains($"reads a value of type {typeof(Private)}.", message);
            Assert.DoesNotContain(Private.Value, message);
        }
        // Not even to sort the keys of a dictionary without an order.
        Assert.Contains($"reads a value of type {typeof(Private)}.", Failure(() => Render("{{#each this}}{{/each}}", new Hashtable { [new Private()] = 1 })));
        Assert.Contains("System.Security.SecureString", Failure(() => Render("{{this}}", new SecureString())));
        Assert.Contains("System.Uri", Failure(() => Render("{{Link}}", new JObject { ["Link"] = new JValue(new Uri("https://example.com")) })));
    }

    [Theory]
    [InlineData("{{Text.Length}}", "\"Length\" in \"Text.Length\"")]
    [InlineData("{{Text.ToString}}", "\"ToString\" in \"Text.ToString\"")]
    [InlineData("{{List.Count}}", "\"Count\" in \"List.Count\"")]
    [InlineData("{{Table.TableName}}", "\"TableName\" in \"Table.TableName\"")]
    [InlineData("{{Table.0.Table}}", "\"Table\" in \"Table.0.Table\"")]
    [InlineData("{{List.5}}", "\"5\" in \"List.5\"")]
    [InlineData("{{Nothing.Name}}", "\"Name\" in \"Nothing.Name\"")]
    [InlineData("{{text}}", "\"text\"")]
    [InlineData("{{#if Typo}}{{/if}}", "\"Typo\"")]
    [InlineData("{{#each Typo}}{{/each}}", "\"Typo\"")]
    public void StrictModeNamesWhatIsMissing(string template, string name)
    {
        var data = new Dictionary<string, object?> { ["Text"] = "private", ["List"] = new[] { 1 }, ["Table"] = Orders(), ["Nothing"] = DBNull.Value };
        Assert.Equal($"Line 1, column 1: {name} is not in the data. Names are case-sensitive.", Failure(() => Render(template, data)));
        Assert.Equal("", Render(template, data, step => step.Strict = false));
        // Studio can keep a cleared field as an empty argument.
        Assert.Throws<TemplateException>(() => Render(template, data, step => step.Strict = new()));
        Assert.Throws<TemplateException>(() => Render(template, data, step => step.Strict = null!));
    }

    [Theory]
    [InlineData("{{List}}", "\"List\" has several values.")]
    [InlineData("{{#each Text}}{{/each}}", "\"Text\" is a single value and not a list.")]
    [InlineData("{{../Text}}", "\"../Text\" leads out of the data.")]
    [InlineData("{{@index}}", "\"@index\" exists only inside of an #each block.")]
    [InlineData("{{#each List}}{{@key}}{{/each}}", "\"@key\" exists only")]
    [InlineData("{{Text:N2}}", "cannot have a format")]
    [InlineData("{{Number:Q}}", "does not work for a value of type Int32.")]
    public void ExplainsATemplateThatDoesNotFitTheData(string template, string message)
    {
        var data = new Dictionary<string, object> { ["Text"] = "private", ["List"] = new[] { 1 }, ["Number"] = 5 };
        var failure = Failure(() => Render(template, data, step => step.Strict = false));
        Assert.Contains(message, failure);
        Assert.DoesNotContain("private", failure);
    }

    [Fact]
    public void EncodesEveryValueUnlessTheTagSaysOtherwise()
    {
        var data = new Dictionary<string, object> { ["Text"] = "<script>alert(\"1\" & '2')</script> \u00e4\ud83d\ude00", ["<key>"] = "x" };
        const string encoded = "&lt;script&gt;alert(&quot;1&quot; &amp; &#39;2&#39;)&lt;/script&gt; \u00e4\ud83d\ude00";
        Assert.Equal(encoded, Render("{{Text}}", data));
        Assert.Equal(encoded, Render("{{Text}}", data, step => step.EncodeHtml = new()));
        Assert.Equal("&lt;key&gt;", Render("{{#each this}}{{#if @last}}{{@key}}{{/if}}{{/each}}", data));
        Assert.Equal(data["Text"], Render("{{{Text}}}", data));
        Assert.Equal(data["Text"], Render("{{Text}}", data, step => step.EncodeHtml = false));
    }

    // A tag in a value stays text.
    [Fact]
    public void NeverReadsAValueAsATemplate() =>
        Assert.Equal("{{b}}", Render("{{a}}", new Dictionary<string, string> { ["a"] = "{{b}}", ["b"] = "x" }));

    [Fact]
    public void TheCultureOfTheComputerDoesNotMatter()
    {
        var data = new Dictionary<string, object?>
        {
            ["n"] = -1234.5m, ["d"] = new DateTime(2026, 4, 3, 8, 30, 0, DateTimeKind.Local), ["o"] = new DateTimeOffset(2026, 4, 3, 8, 30, 0, TimeSpan.FromHours(2)),
            ["day"] = new DateOnly(2026, 4, 3), ["time"] = new TimeOnly(8, 30), ["span"] = TimeSpan.FromMinutes(90), ["double"] = 0.1 + 0.2, ["enum"] = DayOfWeek.Friday, ["guid"] = Guid.Empty
        };
        const string template = "{{n}} {{n:N2}} {{d}} {{d:o}} {{o}} {{day}} {{time}} {{span}} {{double}} {{enum}} {{guid:N}} {{d:dddd}}";
        const string expected = "-1234.5 -1,234.50 2026-04-03 08:30:00 2026-04-03T08:30:00.0000000 2026-04-03 08:30:00 +02:00 2026-04-03 08:30:00 01:30:00 0.30000000000000004 Friday 00000000000000000000000000000000 Friday";
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "", "de-DE", "ar-SA", "tr-TR", "sv-SE" }.Select(CultureInfo.GetCultureInfo).Append(Persian()))
            {
                CultureInfo.CurrentCulture = culture;
                Assert.Equal(expected, Render(template, data));
                Assert.Equal("-1.234,50 Freitag", Render("{{n:N2}} {{d:dddd}}", data, step => step.Culture = "de-DE"));
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("zzz")]
    [InlineData("HH:mm z")]
    [InlineData("U")]
    [InlineData("u")]
    [InlineData("R")]
    [InlineData("r")]
    public void ADateWithoutATimeZoneCannotShowOne(string format)
    {
        var date = new DateTime(2026, 4, 3, 8, 30, 0, DateTimeKind.Local);
        foreach (var kind in new[] { DateTimeKind.Local, DateTimeKind.Unspecified })
            Assert.Contains("needs a time zone", Failure(() => Render($"{{{{this.0:{format}}}}}", new[] { DateTime.SpecifyKind(date, kind) })));
        Assert.Equal(DateTime.SpecifyKind(date, DateTimeKind.Utc).ToString(format, CultureInfo.InvariantCulture),
            Render($"{{{{this.0:{format}}}}}", new[] { DateTime.SpecifyKind(date, DateTimeKind.Utc) }));
        Assert.Equal("08 z z z", Render("{{{this.0:HH 'z' \"z\" \\z}}}", new[] { date }));
        // .NET takes the time zone of the computer for a time on the first day of the calendar, even in UTC.
        Assert.Equal("08:30 +00:00", Render("{{this.0:HH:mm zzz}}", new[] { new DateTime(1, 1, 1, 8, 30, 0, DateTimeKind.Utc) }));
    }

    [Fact]
    public void ADateOutsideOfTheCalendarIsAMistakeWithItsPlace()
    {
        var data = new[] { DateTime.MinValue };
        Assert.Equal("Line 2, column 3: The calendar of the culture does not have this date. Use a format such as yyyy-MM-dd without a culture, or leave the date out.",
            Failure(() => new TemplateRenderer("Test", Persian(), strict: true, encode: true).Render(new TemplateParser(null).ParseText("a\n  {{this.0:d}}"), data)));
        Assert.Equal("0001-01-01", Render("{{this.0:yyyy-MM-dd}}", data));
    }

    [Fact]
    public void AnUnknownCultureIsAMistakeInTheSettings() =>
        Assert.Contains("\"xx-invalid\" is not a known name.", Assert.Throws<ArgumentException>(() => Render("a", null, step => step.Culture = "xx-invalid")).Message);

    [Theory]
    [InlineData(0, false)]
    [InlineData(0.0, false)]
    [InlineData(double.NaN, false)]
    [InlineData("", false)]
    [InlineData(" ", true)]
    [InlineData(-1, true)]
    [InlineData(DayOfWeek.Sunday, true)]
    public void ConditionsAcceptEveryValue(object value, bool expected) =>
        Assert.Equal(expected ? "yes" : "no", Render("{{#if this.0}}yes{{else}}no{{/if}}", new[] { value }));

    [Fact]
    public void StopsATemplateThatNeverEnds()
    {
        static IEnumerable<int> Forever() { for (int i = 0; ; i++) yield return i; }
        var nodes = new TemplateParser(null).ParseText("{{#each this}}{{#if @first}}a{{/if}}{{/each}}");
        string Run(object data, int steps, int output) => new TemplateRenderer("Test", null, strict: true, encode: true) { MaxSteps = steps, MaxOutput = output }.Render(nodes, data);
        Assert.Equal("Line 1, column 1: The template needs more than 1,000 steps.", Failure(() => Run(Forever(), 1000, 1000)));
        Assert.Equal("Line 1, column 15: The template needs more than 1,001 steps.", Failure(() => Run(Forever(), 1001, 1000)));
        Assert.Equal("a", Run(Enumerable.Range(0, 100), 1000, 1));
        // The list, its item, the condition and the text.
        Assert.Equal("a", Run(new[] { 0 }, 4, 1));
        Assert.Contains("more than 3 steps", Failure(() => Run(new[] { 0 }, 3, 1)));

        nodes = new TemplateParser(null).ParseText("\n{{this.0}}");
        Assert.Equal("Line 2, column 1: The result has more than 10 characters.", Failure(() => Run(new[] { "1234567890" }, 10, 10)));
        Assert.Contains("more than 10 characters", Failure(() => Run(new[] { "<<<" }, 10, 10)));
        Assert.Equal("\n&lt;&lt;", Run(new[] { "<<" }, 10, 10));

        // Items that an index passes and conditions that are not true count too.
        nodes = new TemplateParser(null).ParseText("{{this.2147483647}}");
        Assert.Contains("more than 1,000 steps", Failure(() => Run(Forever(), 1000, 10)));
        nodes = new TemplateParser(null).ParseText("{{this.3}}");
        Assert.Equal("3", Run(Forever(), 4, 10));
        Assert.Contains("more than 3 steps", Failure(() => Run(Forever(), 3, 10)));
        nodes = new TemplateParser(null).ParseText("{{#if this.0}}{{else if this.0}}{{else if this.0}}{{/if}}");
        Assert.Equal("", Run(new[] { 0 }, 3, 10));
        Assert.Equal("Line 1, column 33: The template needs more than 2 steps.", Failure(() => Run(new[] { 0 }, 2, 10)));

        // A value, a text and another value.
        nodes = new TemplateParser(null).ParseText("{{this.0}}ab\nc{{this.0}}");
        Assert.Equal("Line 1, column 11: The template needs more than 1 steps.", Failure(() => Run(new[] { "1" }, 1, 10)));
        Assert.Equal("Line 2, column 2: The template needs more than 2 steps.", Failure(() => Run(new[] { "1" }, 2, 10)));
        Assert.Equal("Line 1, column 11: The result has more than 4 characters.", Failure(() => Run(new[] { "1" }, 3, 4)));
        Assert.Equal("1ab\nc1", Run(new[] { "1" }, 3, 6));
        nodes = new TemplateParser(null).ParseText("{{this.0}}{{\"ab\"}}");
        Assert.Equal("Line 1, column 11: The result has more than 2 characters.", Failure(() => Run(new[] { "1" }, 2, 2)));
    }

    [Fact]
    public void StopsToEncodeBehindTheLimit()
    {
        var output = new StringBuilder();
        TemplateValue.Encode(output, new string('"', 1000), 10);
        Assert.Equal(12, output.Length);
    }

    // A condition reads no entry, and a loop reads an entry only when it needs it.
    [Fact]
    public void DoesNotCopyADictionary()
    {
        var map = new Endless();
        Assert.Equal("yes", Render("{{#if this}}yes{{/if}}", map));
        Assert.Equal(0, map.Read);
        var nodes = new TemplateParser(null).ParseText("{{#each this}}{{/each}}");
        Assert.Contains("more than 100 steps", Failure(() => new TemplateRenderer("Test", null, strict: true, encode: true) { MaxSteps = 100 }.Render(nodes, map)));
        Assert.InRange(map.Read, 100, 102);
    }

    [Fact]
    public async Task ConcurrentRunsDoNotShareAnything()
    {
        await Parallel.ForEachAsync(Enumerable.Range(0, 200), async (number, _) =>
        {
            await Task.Yield();
            var rows = Enumerable.Range(0, 20).Select(_ => new Dictionary<string, object> { ["Name"] = $"{number} " }).ToArray();
            Assert.Equal(string.Concat(Enumerable.Repeat($"{number} ", 20)), Render("{{#each Rows}}{{Name}}{{/each}}", new Dictionary<string, object> { ["Rows"] = rows }));
        });
    }

    // The version of ICU or Windows decides which calendar a culture has, so choose it here. This one begins in the year 622.
    private static CultureInfo Persian() => new("fa-IR") { DateTimeFormat = { Calendar = new PersianCalendar() } };

    private static DataTable Orders() => new()
    {
        Columns = { "Order Id", { "Amount", typeof(decimal) }, "Note" },
        Rows = { { "A-1", 1234.5m, "<b>" }, { "A-2", 7m, DBNull.Value } }
    };

    /// <summary>A dictionary that only a reader without a copy can leave.</summary>
    private sealed class Endless : ListDictionary, IDictionary
    {
        internal int Read { get; private set; }
        int ICollection.Count => 1;

        IDictionaryEnumerator IDictionary.GetEnumerator() => new Reader(this);

        private sealed class Reader(Endless map) : IDictionaryEnumerator
        {
            public DictionaryEntry Entry => new(map.Read, null);
            public object Key => map.Read;
            public object? Value => null;
            public object Current => Entry;
            public bool MoveNext() => ++map.Read < 100_000;
            public void Reset() => throw new NotSupportedException();
        }
    }

    private sealed class Private
    {
        internal const string Value = "private-fixture-value";
        public string Text => throw new InvalidOperationException(Value);
        public override string ToString() => throw new InvalidOperationException(Value);
    }
}
