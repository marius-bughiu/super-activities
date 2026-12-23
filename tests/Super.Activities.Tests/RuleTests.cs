using System.Globalization;
using System.Security;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RuleTests
{
    private static readonly object?[] Blank = [null, DBNull.Value, "", " \t\r\n", new SecureString()];
    private const string TextOnly = "The value must be text or a number with at most 15 digits.";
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
        { "date", [Noon, new DateTimeOffset(Noon, TimeSpan.FromHours(2)), DateOnly.FromDateTime(Noon), "2026-12-31", "2026-12-31T12:00:00Z", "2026-12-31 12:00", "12/31/2026"], ["31/12/2026", "2026-02-30", "10:30", "1.5", "December", 46387.0, 5], "The value must be a date such as 2026-12-31." },
        { "date 2026-01-01..2026-12-31", [new DateTime(2026, 1, 1), new DateTime(2026, 12, 31, 23, 59, 59, 999), "12/31/2026"], [new DateTime(2025, 12, 31, 23, 59, 59), new DateTime(2027, 1, 1), "2027-01-01"], "The value must be from 2026-01-01 to 2026-12-31." },
        { "date 2026-12-31", [new DateTime(2026, 12, 31), Noon], [new DateTime(2027, 1, 1)], "The value must be 2026-12-31." },
        { "date ..2026-12-31T12:00", [Noon], [Noon.AddTicks(1)], "The value must be at most 2026-12-31T12:00." },
        { "length 2..3", ["ab", "abc", 12, 123L], ["a", "abcd", 1234], "The number of characters must be from 2 to 3." },
        { "length 10", ["0123456789", 1234567890.0], ["012345678"], "The number of characters must be 10." },
        { "length ..5", ["12345", 'x'], [true, Noon, 1e15, new object()], TextOnly },
        { "regex [A-Z]{2}|x", ["AB", "x"], ["ABC", "xAB", "AB\n", "ab"], "The text does not match the required pattern." },
        { "regex a;b", ["a;b"], ["a"], "The text does not match the required pattern." },
        { "regex a[;]length 5", ["a;length 5"], ["a"], "The text does not match the required pattern." },
        { "email", ["name@example.com"], ["name"], "The value must be one email address such as name@example.com." },
        { "luhn", ["4111 1111 1111 1111", 79927398713L, 79927398713.0], ["79927398710"], "The Luhn check digit does not match." },
        { "luhn", [], [4111111111111111d], TextOnly },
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
    [InlineData("requird", "\"requird\" is not a rule. Separate rules with semicolons and use required, optional, text, integer, number, date, boolean, length, email, luhn, iban, unique, regex.")]
    [InlineData("required number", "required takes no setting.")]
    [InlineData("required; Required", "required is repeated.")]
    [InlineData("required; optional", "required and optional exclude each other.")]
    [InlineData("text; number", "text and number exclude each other.")]
    [InlineData("email x", "email takes no setting.")]
    [InlineData("integer 1.5..2", "integer takes a range of whole numbers such as 1..100, 1.. or ..100.")]
    [InlineData("number 5..1", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("number 1,5..", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("number ..", "number takes a range such as 0.5..100, 0.5.. or ..100 with a decimal point.")]
    [InlineData("date 31.12.2026..", "date takes a range of ISO dates such as 2026-01-01..2026-12-31, 2026-01-01.. or ..2026-12-31.")]
    [InlineData("length", "length needs a number of characters such as 1..50, ..50 or 10.")]
    [InlineData("length -1..5", "length needs a number of characters such as 1..50, ..50 or 10.")]
    [InlineData("regex", "regex needs a valid regular expression and must be the last rule.")]
    [InlineData("regex [private", "regex needs a valid regular expression and must be the last rule.")]
    [InlineData("regex a)|(b", "regex needs a valid regular expression and must be the last rule.")]
    [InlineData("regex [A-Z]+; required", "regex needs a valid regular expression and must be the last rule.")]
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
    }

    [Theory]
    [InlineData("unique", "")]
    [InlineData("required; UNIQUE Order line ; text", "Order line")]
    [InlineData("optional", null)]
    public void OnlyTableColumnsCanShareAKey(string rules, string? key) => Assert.Equal(key, Parse(rules, table: true).Key);

    // The pattern needs far more than a second for this text. The Robot cannot stop a running match.
    [Fact]
    public void ASlowPatternIsReportedAndThenNoLongerTried()
    {
        var field = Parse(@"regex (\w+\s?)*");
        var reader = new ValueReader(CultureInfo.InvariantCulture);
        var slow = new string('a', 60) + "!";
        Assert.All(Enumerable.Range(0, RuleParser.MaxTimeouts), _ =>
            Assert.Equal(("regex", "The pattern could not be checked within 1 second."), Assert.Single(field.Check(slow, reader))));
        Assert.Equal(("regex", "The pattern was too slow for earlier values and was not checked again."), Assert.Single(field.Check("a", reader)));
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
