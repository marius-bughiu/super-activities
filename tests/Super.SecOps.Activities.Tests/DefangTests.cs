using Xunit;

namespace Super.SecOps.Activities.Tests;

public sealed class DefangTests
{
    private static string Defang(string text) => IndicatorText.Defang(text, PublicSuffixList.Bundled, includeUncertain: false);
    private static string Refang(string text) => IndicatorText.Refang(text, PublicSuffixList.Bundled);

    public static IEnumerable<object[]> EveryType => Make.EveryType.Select(one => new object[] { one.Type, one.Value, one.Defanged });

    [Theory, MemberData(nameof(EveryType))]
    public void RefangRestoresEveryType(IndicatorType type, string value, string defanged)
    {
        Assert.Equal(type, Make.Indicator(value).Type);
        Assert.Equal(defanged, Defang(value));
        Assert.Equal(value, Refang(defanged));
        Assert.Equal(defanged, Defang(defanged));
        // Both forms are the same indicator.
        Assert.Equal(Make.Indicator(value).Normalized, Make.Indicator(defanged).Normalized);
        if (value == "setup.zip")
            return;
        string sentence = $"The server uses {value}, which is known.";
        string safe = Defang(sentence);
        Assert.Equal(value == "server.corp" ? sentence : sentence.Replace(value, defanged), safe);
        Assert.Equal(sentence, Refang(safe));
    }

    [Fact]
    public void EveryTypeIsCovered() =>
        Assert.Equal(Enum.GetValues<IndicatorType>().Order(), Make.EveryType.Select(one => one.Type).Distinct().Order());

    [Fact]
    public void TheRestOfTheTextStays()
    {
        const string text = "Array[0] and f(x) [see 1.2.3]\r\n\tsetup.zip has main.py. Go to http://example.com/a.b [now].";
        Assert.Equal(text.Replace("http://example.com", "hxxp://example[.]com"), Defang(text));
        Assert.Equal(text, Refang(Defang(text)));
        Assert.Equal(text, Refang(text));
    }

    [Theory]
    [InlineData("exa\u200Bmple.com", "exa\u200Bmple[.]com")]
    [InlineData("example\uFF0Ecom", "example[\uFF0E]com")]
    [InlineData("\uFF48\uFF54\uFF54\uFF50://example.com", "\uFF48\uFF54\uFF54\uFF50[:]//example[.]com")]
    [InlineData("http:\\/\\/example.com\\/x", "hxxp:\\/\\/example[.]com\\/x")]
    [InlineData("ftp\uFF1A//example.com/x", "ftp[\uFF1A]//example[.]com/x")]
    [InlineData("http\uFF1A\uFF0F\uFF0Fexample.com/x", "hxxp\uFF1A\uFF0F\uFF0Fexample[.]com/x")]
    [InlineData("ana\uFF20example.com", "ana[\uFF20]example[.]com")]
    [InlineData("2001\uFF1Adb8::5", "2001[\uFF1A]db8[:][:]5")]
    public void UnusualCharactersSurvive(string live, string safe)
    {
        Assert.Equal(safe, Defang(live));
        Assert.Equal(live, Refang(safe));
    }

    /// <summary>In a redirect or an archive link the inner URL is often the malicious one.</summary>
    [Theory]
    [InlineData("https://web.archive.org/web/2024/https://evil.com/payload", "hxxps://web[.]archive[.]org/web/2024/hxxps://evil[.]com/payload")]
    [InlineData("https://www.google.com/url?q=https://evil.com/login.php&sa=D.x", "hxxps://www[.]google[.]com/url?q=hxxps://evil[.]com/login.php&sa=D.x")]
    [InlineData("evil.com/redirect?u=https://bad.example.net/x", "evil[.]com/redirect?u=hxxps://bad[.]example[.]net/x")]
    [InlineData("http://a.com/HTTP://EVIL.COM/ftp://b.com:21/x.y", "hxxp://a[.]com/HXXP://EVIL[.]COM/ftp[:]//b[.]com:21/x.y")]
    [InlineData("http://a.com/?u=http://http://b.com", "hxxp://a[.]com/?u=hxxp://hxxp://b[.]com")]
    [InlineData("http://a.com/?u%3Dhttps://user@[2001:db8::5]:80/x", "hxxp://a[.]com/?u%3Dhxxps://user[@][2001[:]db8[:][:]5]:80/x")]
    [InlineData("http://a.com/#http://evil.com%2Fx.php", "hxxp://a[.]com/#hxxp://evil[.]com%2Fx[.]php")]
    [InlineData("http://a.com/?u=intent://b.com&t=12:30", "hxxp://a[.]com/?u=intent://b.com&t=12:30")]
    [InlineData("evil.com/login?email=victim@contoso.com", "evil[.]com/login?email=victim@contoso.com")]
    [InlineData("evil.com/x?ip=2001:db8::5", "evil[.]com/x?ip=2001:db8::5")]
    public void UrlsInsideAUrlAreDefangedToo(string live, string safe)
    {
        foreach (var (before, after) in new[] { (live, safe), ($"Open {live}. Then stop.", $"Open {safe}. Then stop.") })
        {
            Assert.Equal(after, Defang(before));
            Assert.Equal(after, Defang(after));
            Assert.Equal(before, Refang(after));
        }
        Assert.Equal(Make.Indicator(live).Normalized, Make.Indicator(safe).Normalized);
    }

    [Theory]
    [InlineData("The server is 2606:4700:4700::1111. It moved.", "The server is 2606[:]4700[:]4700[:][:]1111. It moved.")]
    [InlineData("([IPv6:2001:db8::5])", "([IPv6:2001[:]db8[:][:]5])")]
    [InlineData("to 203.0.113.5 and later to", "to 203[.]0[.]113[.]5 and later to")]
    [InlineData("example.com:8080", "example[.]com:8080")]
    [InlineData("[2001:db8::5]:443", "[2001[:]db8[:][:]5]:443")]
    [InlineData("http://\U0001D41E.com/", "hxxp://\U0001D41E[.]com/")]
    public void AddressesInASentence(string live, string safe)
    {
        Assert.Equal(safe, Defang(live));
        Assert.Equal(live, Refang(safe));
    }

    [Fact]
    public void MixedFormsAreCompleted() => Assert.Equal("hxxps://login[.]example(dot)com/", Defang("https://login.example(dot)com/"));
}
