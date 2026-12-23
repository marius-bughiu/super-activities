using System.Globalization;
using System.Security;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RuleTests
{
    private static readonly object?[] Blank = [null, DBNull.Value, "", " \t\r\n", new SecureString()];
    private const string TextOrNumber = "The value must be text or a number.";
    private const string RoundedDouble = "The value must be text. A Double rounds numbers with more than 15 digits.";
    private const string TooSlow = "The pattern was too slow for earlier values and was not checked again.";
    private const string RuleNames = "Separate rules with semicolons and use required, optional, text, integer, number, date, boolean, length, email, luhn, iban, unique, regex.";
    private const string SemicolonHint = @" Use \; for a semicolon in a pattern.";
    private const string PatternUsage = "needs a valid regular expression." + SemicolonHint;
    private static readonly DateTime Noon = new(2026, 12, 31, 12, 0, 0);

    // A rule, values that satisfy it, values that do not and the message for those.
    public static TheoryData<string, object?[], object?[], string> Rules => new()
    {
        { "required", ["x", 0, false, Password()], Blank, "The value is missing." },
        { "optional", ["x", 0, Noon], [], "" },
        { "text", ["5", 'x'], [5, true, Noon], "The value must be text." },
        { "boolean", [true, "True", "false"], [1, "yes", "0"], "The value must be True or False." },
        { "integer", [5, -5L, 5m, 5.0, 5f, (byte)5, "5", " -5 ", "5.0", "1e3"], [5.5, 5.5m, "5.5", "1,000", "x", true, Noon, double.NaN, double.PositiveInfinity, 1e300], "The value must be a whole number." },
        { "integer 1..10", [1, 10, "10.0"], [0, 11, "-1"], "The value must be from 1 to 10." },
        { "integer 5..", [5, 500], [4], "The value must be at least 5." },
        { "integer ..5", [5, -500], [6], "The value must be at most 5." },
        { "integer 5", [5, "5"], [4, 6], "The value must be 5." },
        { "number", [1.5, 1.5m, "1.5", "-.5", "15E-1"], ["1,5", "1,234.5", "$1", "0x1F", true], "The value must be a number." },
        { "number -0.5..2.5", [-0.5, 2.5m, "2.50"], [-0.51, "2.51"], "The value must be from -0.5 to 2.5." },
        // A calculated Double or Single differs from the number that people see by less than its last digit.
        { "number ..3.3", [1.1 * 3, 3.3f, 3.3m], [3.30000000000001, 3.30001f, 3.3000000000000003m], "The value must be at most 3.3." },
        { "integer 3", [2.9999999999999996, 3.0000000000000004], [], "" },
        // Decimal would round all of these to a limit or to a whole number.
        { "integer", [], ["1e-29", 1e-29, 1e-40f, "1.00000000000000000000000000001", "0.99999999999999999999999999999999"], "The value must be a whole number." },
        { "number ..0", [0, "0e-40", -0.0, "-1e-29", -1e-29, -1e-40f], ["1e-29", " +1E-29 ", 1e-29, 1e-40f, double.Epsilon], "The value must be at most 0." },
        { "number 0..", ["1e-29", 1e-29], ["-1e-29", -1e-29], "The value must be at least 0." },
        { "number 0.0000000000000000000000000001..0.0000000000000000000000000003", ["1e-28", "1.4e-28", 2e-28, "2.6e-28"], ["0.6e-28", 6e-29, "3.4e-28", 3.4e-28], "The value must be from 0.0000000000000000000000000001 to 0.0000000000000000000000000003." },
        { "number -1..1", ["0.99999999999999999999999999999999", "-0.99999999999999999999999999999999"], ["1.00000000000000000000000000000001", "-1.00000000000000000000000000000001"], "The value must be from -1 to 1." },
        { "number 10..", ["10.0000000000000000000000000000001"], ["9.9999999999999999999999999999999"], "The value must be at least 10." },
        { "date", [Noon, new DateTimeOffset(Noon, TimeSpan.FromHours(2)), DateOnly.FromDateTime(Noon), "2026-12-31", "2026-12-31T12:00:00Z", "2026-12-31 12:00", "12/31/2026"], ["31/12/2026", "2026-02-30", "10:30", "1.5", "December", 46387.0, 5], "The value must be a date such as 2026-12-31." },
        { "date 2026-01-01..2026-12-31", [new DateTime(2026, 1, 1), new DateTime(2026, 12, 31, 23, 59, 59, 999), "12/31/2026"], [new DateTime(2025, 12, 31, 23, 59, 59), new DateTime(2027, 1, 1), "2027-01-01"], "The value must be from 2026-01-01 to 2026-12-31." },
        { "date 2026-12-31", [new DateTime(2026, 12, 31), Noon], [new DateTime(2027, 1, 1)], "The value must be 2026-12-31." },
        { "date ..2026-12-31T12:00", [Noon], [Noon.AddTicks(1)], "The value must be at most 2026-12-31T12:00." },
        { "date ..2026 - 12 - 31", [Noon], [new DateTime(2027, 1, 1)], "The value must be at most 2026 - 12 - 31." },
        { "length 2..3", ["ab", "abc", 12, 123L], ["a", "abcd", 1234], "The number of characters must be from 2 to 3." },
        { "length 10", ["0123456789", 1234567890.0], ["012345678"], "The number of characters must be 10." },
        { "length ..5", ["12345", 'x'], [true, Noon, new object()], TextOrNumber },
        { "length ..16", [1234567890123456L, 1234567890123456m, 999999999999999.0], [1e15, -1e15, double.NaN], RoundedDouble },
        { "length ..9", [9999999f, 123456789], [1e7f, 123456789f], "The value must be text. A Single rounds numbers with more than 7 digits." },
        { "regex [A-Z]{2}|x", ["AB", "x"], ["ABC", "xAB", "AB\n", "ab"], "The text does not match the required pattern." },
        { "regex (?x) [A-Z]+ [0-9]? # letters (and a digit", ["AB", "AB1"], ["1", "AB12", "AB\n"], "The text does not match the required pattern." },
        { "regex #[0-9]+", ["#12"], ["12", "#12\n"], "The text does not match the required pattern." },
        { @"regex a\;b[^\;]*", ["a;b", "a;b\\"], ["a", "a;b;"], "The text does not match the required pattern." },
        { "regex [A-Z]{2}[0-9]{4};", ["AB1234"], ["AB1234;"], "The text does not match the required pattern." },
        { @"regex [a-z]+\\; length 3", [@"ab\"], [@"abc\"], "The number of characters must be 3." },
        { "email", ["name@example.com"], ["name"], "The value must be one email address such as name@example.com." },
        { "luhn", ["4111 1111 1111 1111", 4111111111111111L, 4111111111111111m, 79927398713.0], ["79927398710"], "The Luhn check digit does not match." },
        { "luhn", [], [4111111111111111d], RoundedDouble },
        { "iban", ["GB29NWBK60161331926819"], ["GB30NWBK60161331926819"], "The IBAN check digits do not match." }
    };

    [Theory]
    [MemberData(nameof(Rules), DisableDiscoveryEnumeration = true)]
    public void EachRuleAcceptsAndRejectsTheDocumentedValues(string rule, object?[] accepted, object?[] rejected, string message)
    {
        Assert.All(accepted, value => Assert.Empty(Check(rule, value)));
        Assert.All(rejected, value => Assert.Equal(message, Assert.Single(Check(rule, value))));
    }

    [Fact]
    public void OnlyRequiredRejectsABlankValue()
    {
        foreach (var rule in Rules.Select(row => (string)row[0]).Where(rule => rule != "required"))
        {
            Assert.All(Blank, value => Assert.Empty(Check(rule, value)));
            if (rule != "optional") Assert.All(Blank, value => Assert.Single(Check("required;" + rule, value)));
        }
    }

    [Fact]
    public void EveryFailedRuleIsReportedOnceInItsOrder() => Assert.Equal(
        ["The number of characters must be at least 10.", "The value must be a number.", "The text does not match the required pattern."],
        Check(" LENGTH 10.. ;; Number ;required;\r\n\tregex [0-9]+", "abc"));

    // The current culture differs between Robots and must not matter.
    [Theory]
    [InlineData("", "1.5", "1,5")]
    [InlineData("de-DE", "1,5", "1.5")]
    public void NumbersInTextFollowOnlyTheChosenCulture(string culture, string accepted, string rejected) => Under("fr-FR", () =>
    {
        Assert.Empty(Check("number 1.5..1.5", accepted, culture));
        Assert.Single(Check("number", rejected, culture));
        Assert.Empty(Check("number 1.5..1.5; length 3", 1.5, culture));
    });

    [Theory]
    [InlineData("", "02/01/2026", "2/1/2026", "02/01/2026 13:45", "Sunday, 01 February 2026")]
    [InlineData("en-US", "2/1/2026", "02/01/2026 1:45 PM")]
    [InlineData("de-DE", "01.02.2026", "1.2.2026 13:45", "1. Februar 2026")]
    [InlineData("en-GB", "01/02/2026", "1/2/2026")]
    public void DatesInTextFollowTheChosenCultureOrIso(string culture, params string[] accepted) => Under("fr-FR", () =>
        Assert.All([.. accepted, "2026-02-01", "2026-02-01T13:45:10.123+05:00"], text => Assert.Empty(Check("date 2026-02-01", text, culture))));

    // Excel writes a date with a time as "m/d/yyyy h:mm", also where people use AM and PM. Some cultures such as the last two
    // can list a 12-hour time without a marker on .NET 8. It must not turn 12:30 into 00:30. The short Arabic date has
    // invisible direction marks that nobody types. The Bulgarian one has a no-break space, which .NET 6 handles differently.
    [Theory]
    [InlineData("")]
    [InlineData("en-US")]
    [InlineData("en-GB")]
    [InlineData("en-AU")]
    [InlineData("en-IN")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("fr-CA")]
    [InlineData("sv-SE")]
    [InlineData("da-DK")]
    [InlineData("fi-FI")]
    [InlineData("pt-BR")]
    [InlineData("ja-JP")]
    [InlineData("ko-KR")]
    [InlineData("ar-AE")]
    [InlineData("bg-BG")]
    [InlineData("zh-CN")]
    [InlineData("zh-TW")]
    [InlineData("hi-IN")]
    public void EveryCultureReadsADateWithATwentyFourHourTime(string culture)
    {
        var format = CultureInfo.GetCultureInfo(culture);
        var reader = new ValueReader(format);
        var day = new DateTime(2026, 2, 1);
        foreach (var date in new[] { day.ToString("d", format), day.ToString("d", format).Replace("\u200F", ""), day.ToString("D", format), "2026-02-01" })
        {
            foreach (var (time, hours) in new[] { ("", 0), ("8:30", 8.5), ("08:30", 8.5), ("8:30:00", 8.5), ("12:30", 12.5), ("0:30", 0.5), ("13:45", 13.75), ("20:30:00.000", 20.5) })
                Assert.Equal(day.AddHours(hours), reader.Date($"{date} {time}"));
        }
    }

    [Theory]
    [InlineData("en-US", "2/1/2026 12:30 AM", 0.5)]
    [InlineData("en-US", "2/1/2026 08:30:00 PM", 20.5)]
    [InlineData("en-US", "February 1, 2026 12:30 PM", 12.5)]
    [InlineData("en-GB", "01/02/2026 8:30 pm", 20.5)]
    [InlineData("ko-KR", "2026. 2. 1. {pm} 8:30", 20.5)]
    public void AMarkerForMorningOrAfternoonFollowsTheCulture(string culture, string text, double hours)
    {
        var format = CultureInfo.GetCultureInfo(culture);
        // The operating system supplies the markers. The Korean ones differ between Linux and macOS.
        text = text.Replace("{pm}", format.DateTimeFormat.PMDesignator);
        Assert.Equal(new DateTime(2026, 2, 1).AddHours(hours), new ValueReader(format).Date(text));
    }

    // These calendars count their years differently.
    [Theory]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    public void AnIsoDateMeansTheSameInEveryCalendar(string culture) =>
        Assert.Empty(Check("date 2026-12-31", "2026-12-31", culture));

    // One mistake in a row, and what the message must say about it.
    [Theory]
    [InlineData("", "rules are missing. Use optional to accept every value.")]
    [InlineData(" ; ", "rules are missing. Use optional to accept every value.")]
    [InlineData("requird", "\"requird\" is not a rule. " + RuleNames)]
    [InlineData("required number", "required takes no setting.")]
    [InlineData("required; Required", "required is repeated.")]
    [InlineData("required; optional", "required and optional exclude each other.")]
    [InlineData("text; number", "text and number exclude each other.")]
    [InlineData("email x", "email takes no setting.")]
    [InlineData("integer 1.5..2", "integer takes a range of whole numbers such as 1..100, 1.. or ..100.")]
    [InlineData("number 5..1", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("number 1,5..", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("number 1e-29..", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("integer 1.00000000000000000000000000001", "integer takes a range of whole numbers such as 1..100, 1.. or ..100.")]
    [InlineData("number ..", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("date 31.12.2026..", "date takes a range of ISO dates such as 2026-01-01..2026-12-31, 2026-01-01.. or ..2026-12-31.")]
    [InlineData("length", "length needs a number of characters such as 1..50, ..50 or 10.")]
    [InlineData("length -1..5", "length needs a number of characters such as 1..50, ..50 or 10.")]
    [InlineData("regex", "regex " + PatternUsage)]
    [InlineData("regex [private", "regex " + PatternUsage)]
    [InlineData("regex a)|(b", "regex " + PatternUsage)]
    [InlineData("regex [A-Z]+; regex [0-9]+", "regex is repeated.")]
    [InlineData("regex [A-Z]+; requird", "\"requird\" is not a rule. " + RuleNames + SemicolonHint)]
    [InlineData("regex [A-Z]+; min 3", "\"min\" is not a rule. " + RuleNames + SemicolonHint)]
    [InlineData("regex a;b", "\"b\" is not a rule. " + RuleNames + SemicolonHint)]
    [InlineData("unique", "unique works only for the columns of a data table.")]
    public void AMistakeInTheRulesNamesTheFieldAndTheFix(string rules, string mistake)
    {
        var mistakes = new List<string>();
        RuleParser.Parse("in_Amount", rules, table: false, mistakes);
        Assert.Equal("\"in_Amount\": " + mistake, Assert.Single(mistakes));
    }

    [Fact]
    public void EveryMistakeInARowIsReported()
    {
        var mistakes = new List<string>();
        RuleParser.Parse(" ", "requird; integer x; date; optional 1", table: true, mistakes);
        string[] expected = ["Rules has a row without a name.", "\" \": \"requird\" is not a rule.", "\" \": integer takes a range", "\" \": optional takes no setting.",
            "\" \": integer and date exclude each other."];
        Assert.Equal(expected.Length, mistakes.Count);
        Assert.All(expected.Zip(mistakes), pair => Assert.StartsWith(pair.First, pair.Second));

        // Both parts of a pattern that was split by its semicolon are mistakes.
        mistakes.Clear();
        RuleParser.Parse("in_List", "regex [^;]+", table: false, mistakes);
        Assert.Equal(["\"in_List\": regex " + PatternUsage, "\"in_List\": \"]+\" is not a rule. " + RuleNames + SemicolonHint], mistakes);
    }

    [Theory]
    [InlineData("unique", "")]
    [InlineData("required; UNIQUE Order line ; text", "Order line")]
    [InlineData("optional", null)]
    public void OnlyTableColumnsCanShareAKey(string rules, string? key) => Assert.Equal(key, Parse(rules, table: true).Key);

    // The Robot cannot stop a running match. The pattern needs far more than a second for 60 letters. For 18 letters it needs
    // some milliseconds, which would add up to hours in a long table without ever reaching the limit for one value.
    [Theory]
    [InlineData(60, "The pattern could not be checked within 1 second.")]
    [InlineData(18, "The text does not match the required pattern.")]
    public void ASlowPatternIsReportedAndSoonNoLongerTried(int letters, string first)
    {
        var field = Parse(@"regex (\w+\s?)*");
        var reader = new ValueReader(CultureInfo.InvariantCulture);
        string Message(string value) => Assert.Single(field.Check(value, reader)).Message;
        Assert.Equal(first, Message(new string('a', letters) + "!"));
        Assert.Contains(TooSlow, Enumerable.Range(0, 1000).Select(_ => Message(new string('a', letters) + "!")));
        Assert.Equal(TooSlow, Message("a"));
    }

    private static string[] Check(string rules, object? value, string culture = "") =>
        [.. Parse(rules).Check(value, new ValueReader(CultureInfo.GetCultureInfo(culture))).Select(problem => problem.Message)];

    private static SecureString Password()
    {
        var password = new SecureString();
        password.AppendChar('x');
        return password;
    }

    private static FieldRules Parse(string rules, bool table = false)
    {
        var mistakes = new List<string>();
        var field = RuleParser.Parse("in_Amount", rules, table, mistakes);
        Assert.Empty(mistakes);
        return field;
    }

    private static void Under(string culture, Action test)
    {
        var current = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try { test(); }
        finally { CultureInfo.CurrentCulture = current; }
    }
}
