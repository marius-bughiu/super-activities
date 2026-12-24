using System.Data;
using Xunit;

namespace Super.SecOps.Activities.Tests;

public sealed class MatchTests
{
    private static (string[] Matches, string[] Unmatched, string[] Unrecognized) Match(object indicators, object list, bool subdomains = false, string? column = null)
    {
        var outputs = Make.Run(new MatchIndicators { Indicators = new(_ => indicators), List = new(_ => list), IncludeSubdomains = subdomains, Column = column! });
        return ([.. ((IndicatorMatch[])outputs["Matches"]).Select(one => $"{one.Indicator.Normalized} {one.EntryIndex}:{one.Entry}")],
            [.. ((Indicator[])outputs["Unmatched"]).Select(one => one.Normalized)], (string[])outputs["Unrecognized"]);
    }

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5", true)]
    [InlineData("203.0.113.5", "203[.]0[.]113[.]0/24", true)]
    [InlineData("203.0.114.5", "203.0.113.0/24", false)]
    [InlineData("203.0.113.5", "0.0.0.0/0", true)]
    [InlineData("203.0.113.0/25", "203.0.113.0/24", true)]
    [InlineData("203.0.113.0/24", "203.0.113.0/25", false)]
    [InlineData("0313.0.0161.5", "203.0.113.5", true)]
    [InlineData("::ffff:203.0.113.5", "203.0.113.0/24", true)]
    [InlineData("203.0.113.5", "2001:db8::/32", false)]
    [InlineData("2001:db8:0:0::1", "2001:db8::/32", true)]
    [InlineData("2001:db9::1", "2001:db8::/32", false)]
    [InlineData("203.0.113.5", "::/0", false)]
    [InlineData("LOGIN[.]example.com", "login.example.com", true)]
    [InlineData("login.example.com", "example.com", false)]
    [InlineData("login.example.com", "*.example.com", true)]
    [InlineData("example.com", "*.example.com", false)]
    [InlineData("badexample.com", "*.example.com", false)]
    [InlineData("setup.zip", "*.zip", true)]
    [InlineData("http://login.example.com/a", "login.example.com", true)]
    [InlineData("http://login.example.com/a", "*[.]example[.]com", true)]
    [InlineData("login.example.com", "*[.]example(dot)com", true)]
    [InlineData("login.example.com", "*[dot]example[dot]com", true)]
    [InlineData("login.example.com", " \u200B*.EXAMPLE\u3002com ", true)]
    [InlineData("http://login.example.com/a", "hxxp://login.example.com:80/a", true)]
    [InlineData("http://login.example.com/a", "http://login.example.com/b", false)]
    [InlineData("http://203.0.113.5:8080/", "203.0.113.0/24", true)]
    [InlineData("http://[2001:db8::1]/", "2001:db8::/32", true)]
    [InlineData("http://example.com@evil.example/", "example.com", false)]
    [InlineData("203.0.113.5:4444", "203.0.113.0/24", true)]
    [InlineData("[2001:db8::1]:443", "2001:db8::/32", true)]
    [InlineData("example.com:443", "example.com", true)]
    [InlineData("example.com:443", "example.com:443", true)]
    [InlineData("example.com", "example.com:443", false)]
    [InlineData("example.com/?u=a@evil.example", "example.com", true)]
    [InlineData("a@example.com", "example.com", true)]
    [InlineData("a@example.com", "A@Example.com", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", "0123456789abcdef0123456789abcdef", true)]
    [InlineData("cve-2026-31337", "CVE-2026-31337", true)]
    public void EntriesCoverTheirValues(string value, string entry, bool covered)
    {
        var (matches, unmatched, unrecognized) = Match(new[] { value }, new[] { entry });
        Assert.Equal((covered ? 1 : 0, covered ? 0 : 1, 0), (matches.Length, unmatched.Length, unrecognized.Length));
    }

    [Fact]
    public void AWildcardKeepsItsTextAndNeedsAName()
    {
        var (matches, _, unrecognized) = Match(new[] { "a.example.com" }, new[] { "*", "*.", "*.a b", "a.*.com", "*[dot]example[dot]com" });
        Assert.Equal(["a.example.com 4:*[dot]example[dot]com"], matches);
        Assert.Equal(4, unrecognized.Length);
    }

    [Fact]
    public void TheMostSpecificEntryWins()
    {
        string[] list = ["203.0.0.0/16", "203.0.113.0/24", "", "203.0.113.0/24", "*.com", "*.example.com", "example.com"];
        Assert.Equal(["203.0.113.5 1:203.0.113.0/24", "203.0.1.1 0:203.0.0.0/16", "a.example.com 5:*.example.com", "example.com 6:example.com"],
            Match(new List<string> { "203.0.113.5", "203.0.1.1", "a.example.com", "example.com" }, list).Matches);
    }

    [Fact]
    public void SubdomainsAreOptional()
    {
        Assert.Empty(Match("a.b.example.com", "example.com").Matches);
        Assert.Single(Match("a.b.example.com", "example.com", subdomains: true).Matches);
    }

    [Fact]
    public void ATableColumnCanBeTheList()
    {
        var table = new DataTable { Columns = { "Comment", "Address" } };
        table.Rows.Add("head office", "203.0.113.0/24");
        table.Rows.Add("typing error", "203.0.113.0/240");
        table.Rows.Add("empty", null);
        var (matches, _, unrecognized) = Match(ExtractionTests.Find("From 203.0.113.5"), table, column: "Address");
        Assert.Equal(["203.0.113.5 0:203.0.113.0/24"], matches);
        Assert.Equal(["203.0.113.0/240"], unrecognized);
        Assert.Contains("Missing", Assert.Throws<ArgumentException>(() => Match("a.example", table, column: "Missing")).Message);
        Assert.Throws<ArgumentException>(() => Match("a.example", new DataTable()));
        // The first column is the default.
        Assert.Equal(3, Match("203.0.113.5", table).Unrecognized.Length);
    }

    [Fact]
    public void WrongInputsFailWithoutTheirContent()
    {
        Assert.Contains("Indicators is empty", Assert.Throws<ArgumentException>(() => Match(null!, "a.example")).Message);
        Assert.Contains("Int32", Assert.Throws<ArgumentException>(() => Match("a.example", 5)).Message);
        Assert.Equal(["not one"], Match(new object?[] { "not one", null, DBNull.Value }, Array.Empty<string>()).Unrecognized);
    }

    [Fact]
    public void LargeListsStayFast()
    {
        var list = Enumerable.Range(0, 50_000).Select(i => $"10.{i >> 16 & 255}.{i >> 8 & 255}.{i & 255}").Append("203.0.113.0/24").ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(20_000, Match(Enumerable.Repeat("203.0.113.5", 20_000).ToList(), list).Matches.Length);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), watch.Elapsed.ToString());
    }
}
