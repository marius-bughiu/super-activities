using System.Diagnostics;
using Xunit;
using static Super.SecOps.Activities.IndicatorHints;
using static Super.SecOps.Activities.IndicatorType;

namespace Super.SecOps.Activities.Tests;

public sealed class ExtractionTests
{
    internal static Indicator[] Find(string text, bool includeUncertain = false) =>
        [.. ExtractIocs.Find(text, PublicSuffixList.Bundled, includeUncertain)];

    private static string Show(string text, bool includeUncertain = false) =>
        string.Join(" ", Find(text, includeUncertain).Select(one => $"{one.Type}:{one.Normalized}"));

    [Theory]
    [InlineData("open setup.zip and movie.mov")]
    [InlineData("install.sh, main.py, libcrypto.so, notes.md, C:\\Tools\\command.com, /usr/share/example.com")]
    [InlineData("kernel32.dll invoice.pdf report.docx index.html page.aspx")]
    [InlineData("archive.tar.zip and 2026.12.zip and invoice.pdf.zip")]
    [InlineData("version 10.0.19041.1, v 1.2.3.4, build 6.1.7601.17514, v1.2.3.4, Chrome/120.0.0.0 and 11.2.0.4 or earlier")]
    [InlineData("1.2.3 1.2.3.4.5 999.1.1.1 2026.12.03 1.234.567,89 3.14")]
    [InlineData("System.IO, Paint.NET, ASP.NET, vb.net, $env.name, #main.news and foo.name()")]
    [InlineData("It ended.In 2024 nobody knew.")]
    [InlineData("std::vector ab::cd a::b x[::2] :: ::8 12:30:45 00:11:22:33:44:55 00:11:22:33:44:55:66:77")]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301 12345678901234567890123456789012 aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("Transfer Server 11.2.0.4 and earlier are affected, Transfer Server 11.2.0.4 and later, 7.4.1.2 and older versions")]
    [InlineData("commit 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("CVE-20 CVE-2026-123 CVE-2026-00001 XCVE-2026-12345 T1234X XT1234 T12345 T9999 T-1000 t1566 T1566.0011")]
    [InlineData("user@localhost @scope/pkg.name a@b git@host.example:team/project")]
    [InlineData("nothing.nosuchtld notatld.nosuchsuffix com co.uk .com")]
    [InlineData("http:// http://. https://-/ file:///etc/passwd javascript://x mailto:x http://1.2.3.4.5/ http://999.1.1.1/")]
    [InlineData("")]
    public void TextWithoutIndicators(string text) => Assert.Equal("", Show(text));

    /// <summary>The table "Know the mistakes" in docs/ioc-toolkit.md. Update it when one of these improves.</summary>
    [Theory]
    [InlineData("Agent 7.4.1.2", "IPv4:7.4.1.2")]
    [InlineData("build.rs, parser.pl and x.id", "Domain:build.rs Domain:parser.pl Domain:x.id")]
    [InlineData("Evil.Com", "")]
    [InlineData("evil dot com", "")]
    [InlineData("https://exa\nmple.com", "Url:https://exa/ Domain:mple.com")]
    [InlineData("198.051.100.010", "IPv4:198.41.100.8")]
    [InlineData("Server.corp", "")]
    [InlineData("Host 203.0.113.5 and later, others", "")]
    [InlineData("2001:db8::1-2001:db8::9", "")]
    [InlineData("https://a.example,ops@example.com", "Url:https://a.example,ops@example.com/")]
    [InlineData("https://a.example/?u=https://b.example/", "Url:https://a.example/?u=https://b.example/")]
    public void DocumentedMistakes(string text, string expected) => Assert.Equal(expected, Show(text));

    [Theory]
    [InlineData("setup.zip", LikelyFileName)]
    [InlineData("C:\\Tools\\command.com", LikelyFileName)]
    [InlineData("version 10.0.1.1", LikelyVersion)]
    [InlineData("commit 0123456789abcdef0123456789abcdef01234567", LikelyCodeOrProse)]
    [InlineData("It ended.In 2024", LikelyCodeOrProse)]
    public void UncertainValuesSayWhy(string text, IndicatorHints hint) =>
        Assert.True(Assert.Single(Find(text, includeUncertain: true)).Hints.HasFlag(hint));

    [Theory]
    [InlineData("setup[.]zip", "Domain:setup.zip")]
    [InlineData("hxxp://setup.zip/", "Url:http://setup.zip/")]
    [InlineData("https://files.zip/a", "Url:https://files.zip/a")]
    [InlineData("www.files.zip files.example.zip", "Domain:www.files.zip Domain:files.example.zip")]
    [InlineData("version 203[.]0[.]113[.]4", "IPv4:203.0.113.4")]
    [InlineData("panel[.]nosuchsuffix", "Domain:panel.nosuchsuffix")]
    public void BracketsAndSchemesOutweighThoseSigns(string text, string expected) => Assert.Equal(expected, Show(text));

    [Theory]
    [InlineData("203.0.113.5", "IPv4:203.0.113.5")]
    [InlineData("0313.0.0161.05", "IPv4:203.0.113.5")]
    [InlineData("0xCB.0x0.0x71.0x5", "IPv4:203.0.113.5")]
    [InlineData("00000000000000000313.00.00000161.5", "IPv4:203.0.113.5")]
    [InlineData("http://3405803781/", "Url:http://203.0.113.5/")]
    [InlineData("http://0xcb007105/", "Url:http://203.0.113.5/")]
    [InlineData("http://0x000000000000000000cb007105/", "Url:http://203.0.113.5/")]
    [InlineData("http://00000000000000000313.0x.0161.5/", "Url:http://203.0.113.5/")]
    [InlineData("http://203.0.28933/", "Url:http://203.0.113.5/")]
    [InlineData("203.0.113.5:8443", "IPv4:203.0.113.5")]
    [InlineData("203.0.113.5/udp 203.0.113.5:53/udp", "IPv4:203.0.113.5 IPv4:203.0.113.5")]
    [InlineData("203.0.113.5/24.", "IPv4:203.0.113.0/24")]
    [InlineData("203.0.113.5/33 203.0.113.5/x", "IPv4:203.0.113.5 Url:http://203.0.113.5/x")]
    [InlineData("203.0.113.5/203.0.113.9", "IPv4:203.0.113.5 IPv4:203.0.113.9")]
    [InlineData("2001:db8::1", "IPv6:2001:db8::1")]
    [InlineData("2001:0DB8:0000:0000:0001:0000:0000:0001", "IPv6:2001:db8::1:0:0:1")]
    [InlineData("fe80::1%eth0", "IPv6:fe80::1")]
    [InlineData("[2001:db8::1]:443", "IPv6:2001:db8::1")]
    [InlineData("addr:2001:db8::1", "IPv6:2001:db8::1")]
    [InlineData("addr: 2001:db8::1, next", "IPv6:2001:db8::1")]
    [InlineData("2001:db8:1::/48", "IPv6:2001:db8:1::/48")]
    [InlineData("::ffff:203.0.113.5", "IPv6:::ffff:203.0.113.5")]
    [InlineData("::1", "IPv6:::1")]
    [InlineData("http://[2001:DB8::1]:8080/a", "Url:http://[2001:db8::1]:8080/a")]
    [InlineData("http://[fe80::1%25eth0]/a", "Url:http://[fe80::1]/a")]
    // The end of a sentence, a list with comments and quoted ranges.
    [InlineData("The server is 2606:4700:4700::1111. It moved.", "IPv6:2606:4700:4700::1111")]
    [InlineData("It uses 2001[:]db8[:][:]1.", "IPv6:2001:db8::1")]
    [InlineData("2001:db8::1x", "")]
    [InlineData("Block 203.0.113.0/24: seen, 2606:4700::/32: seen", "IPv4:203.0.113.0/24 IPv6:2606:4700::/32")]
    [InlineData("203.0.113.0/24:443", "IPv4:203.0.113.0/24")]
    // Labels that end in a hexadecimal digit. The first one is an address literal of RFC 5321.
    [InlineData("Received: from mx ([IPv6:2001:db8::5]) by x", "IPv6:2001:db8::5")]
    [InlineData("src:2001:db8::5 dst:2001:db8::6 source:2001:db8::7", "IPv6:2001:db8::5 IPv6:2001:db8::6 IPv6:2001:db8::7")]
    [InlineData("v=spf1 ip6:2001:db8::/32 -all", "IPv6:2001:db8::/32")]
    [InlineData("face1:2001:db8::5 source:::1", "IPv6:2001:db8::5 IPv6:::1")]
    [InlineData("x2001:db8::5 node::a::1 Rc::1:2 code::ab:1:2:3:4:5:6", "")]
    public void AddressesInEveryForm(string text, string expected) => Assert.Equal(expected, Show(text));

    [Theory]
    [InlineData("HTTPS://WWW.Example.COM:443/A?b=C#d", "https://www.example.com/A?b=C#d")]
    [InlineData("http://example.com:080", "http://example.com/")]
    [InlineData("http://example.com:00000/a", "http://example.com:0/a")]
    [InlineData("http://example.com:/a", "http://example.com/a")]
    [InlineData("http://example.com./a/./b/../c", "http://example.com/a/c")]
    [InlineData("http://example.com/%7euser/%2f%zz", "http://example.com/~user/%2F%25zz")]
    [InlineData("http:\\\\example.com\\a", "http://example.com/a")]
    [InlineData("http:////example.com/a", "http://example.com/a")]
    [InlineData("http://ex%61mple.com/", "http://example.com/")]
    [InlineData("http://user:pass@example.com/", "http://user:pass@example.com/")]
    [InlineData("http://user@name@example.com/x", "http://user%40name@example.com/x")]
    [InlineData("http://user%40name@example.com/x", "http://user%40name@example.com/x")]
    [InlineData("http://a=b:c:d;e%3A@example.com/", "http://a%3Db:c%3Ad%3Be%3A@example.com/")]
    [InlineData("http://a%3Ab@example.com/", "http://a%3Ab@example.com/")]
    [InlineData("http://user:@example.com/", "http://user@example.com/")]
    [InlineData("http://:@example.com/", "http://example.com/")]
    [InlineData("http://@example.com/a@b:c;d=e?f@g#h@i", "http://example.com/a@b:c;d=e?f@g#h@i")]
    [InlineData("http://example.com@evil.example/", "http://example.com@evil.example/")]
    [InlineData("http://intranet/start", "http://intranet/start")]
    [InlineData("h**p://example.com", "http://example.com/")]
    [InlineData("hXXps://example.com", "https://example.com/")]
    [InlineData("fxp://example.com/x", "ftp://example.com/x")]
    [InlineData("hxxp[:]//example[.]com", "http://example.com/")]
    [InlineData("hxxp[://]example[.]com", "http://example.com/")]
    [InlineData("http://exa\u200Bmple.com/", "http://example.com/")]
    [InlineData("http://example.com/a.", "http://example.com/a")]
    [InlineData("(see http://example.com/a)", "http://example.com/a")]
    [InlineData("http://example.com/a_(b)", "http://example.com/a_(b)")]
    [InlineData("<a href=\"http://example.com/a\">", "http://example.com/a")]
    [InlineData("url='http://example.com/a'", "http://example.com/a")]
    [InlineData("GET http://example.com/a\\nHost", "http://example.com/a")]
    [InlineData("http://example.com?q=http://example.net/", "http://example.com/?q=http://example.net/")]
    [InlineData("hxxp://evil(.)example/x", "http://evil.example/x")]
    [InlineData("http://http://evil.example/x", "http://evil.example/x")]
    [InlineData("http://evil.example:/x", "http://evil.example/x")]
    [InlineData("evil[.]example:8080/x", "http://evil.example:8080/x")]
    // The user part ends at the last at sign in front of the path. Browsers open evil.com.
    [InlineData("See https://paypal.com;login@evil.com/x now", "https://paypal.com%3Blogin@evil.com/x")]
    [InlineData("https://paypal.com,login@evil.com/x", "https://paypal.com,login@evil.com/x")]
    [InlineData("https://paypal.com(x)@evil.com/x", "https://paypal.com(x)@evil.com/x")]
    [InlineData("https://paypal.com)@evil.com/x", "https://paypal.com)@evil.com/x")]
    [InlineData("https://paypal.com'@evil.com/x", "https://paypal.com'@evil.com/x")]
    [InlineData("(https://example.com)", "https://example.com/")]
    [InlineData("https://example.com(@user)", "https://example.com/")]
    // Everything inside the path belongs to the URL.
    [InlineData("Open evil.com/login?email=victim@contoso.com now", "http://evil.com/login?email=victim@contoso.com")]
    [InlineData("evil[.]com/login?email=victim[@]contoso[.]com", "http://evil.com/login?email=victim@contoso.com")]
    [InlineData("evil.com/redirect?u=https://bad.example.net/x", "http://evil.com/redirect?u=https://bad.example.net/x")]
    [InlineData("evil.com/redirect?u=hxxps://bad[.]example[.]net/x", "http://evil.com/redirect?u=https://bad.example.net/x")]
    [InlineData("evil.com/x?ip=2001:db8::5", "http://evil.com/x?ip=2001:db8::5")]
    [InlineData("203.0.113.5/a?u=bob@contoso.com", "http://203.0.113.5/a?u=bob@contoso.com")]
    [InlineData("https://web.archive.org/web/2024/hXXps://evil[.]com/a", "https://web.archive.org/web/2024/https://evil.com/a")]
    // Letters in bold and in circles, and digits in circles.
    [InlineData("https://\U0001D429\U0001D41Aypal-login.com/x", "https://paypal-login.com/x")]
    [InlineData("http://\u24D4vil.com/x", "http://evil.com/x")]
    [InlineData("\U0001D421\U0001D42D\U0001D42D\U0001D429://\U0001D41E\U0001D42F\U0001D422\U0001D425.com/x", "http://evil.com/x")]
    [InlineData("http://\u2460\u2461\u2466.\u24EA.\u24EA.\u2460/x", "http://127.0.0.1/x")]
    [InlineData("http://evil\u00B2.com/x", "http://evil2.com/x")]
    [InlineData("http://%65vil%2Ecom/x", "http://evil.com/x")]
    [InlineData("http://example%E3%80%82com/x", "http://example.com/x")]
    [InlineData("http://www%EF%BC%8Eexample%EF%BD%A1com/x", "http://www.example.com/x")]
    [InlineData("http://example%E3%80%82com%E3%80%82:80/x", "http://example.com/x")]
    [InlineData("http://%EF%BD%85xample%C2%AD.com/x", "http://example.com/x")]
    [InlineData("http://127%E3%80%820%E3%80%820%E3%80%821/x", "http://127.0.0.1/x")]
    [InlineData("http://%EF%BC%91%EF%BC%92%EF%BC%97.0.0.1/x", "http://127.0.0.1/x")]
    public void UrlsAreNormalized(string text, string expected)
    {
        var url = Assert.Single(Find(text));
        Assert.Equal((Url, expected), (url.Type, url.Normalized));
    }

    /// <summary>Browsers read full-width letters as plain ones in the host only. In a path they name another page.</summary>
    [Theory]
    [InlineData("https://\uFF45xample.com/\uFF21", "https://example.com/%EF%BC%A1", None)]
    [InlineData("https://example.com/a?q=\uFF21\uFF0Eb#\U0001D41A", "https://example.com/a?q=%EF%BC%A1%EF%BC%8Eb#%F0%9D%90%9A", None)]
    [InlineData("example.com/x\u00B2y", "http://example.com/x%C2%B2y", AssumedScheme)]
    [InlineData("https://\uFF41@example.com/", "https://%EF%BD%81@example.com/", None)]
    [InlineData("https://example.com\uFF0Fa\uFF0Fb", "https://example.com/a%EF%BC%8Fb", None)]
    [InlineData("https://example.com/a[\uFF0E]b/hxxp://\uFF41[.]com", "https://example.com/a.b/http://%EF%BD%81.com", None)]
    // Nobody can click on a scheme in full-width letters.
    [InlineData("\uFF48\uFF54\uFF54\uFF50://\uFF41@example.com/\uFF41", "http://a@example.com/a", None)]
    // The layout of a page adds these to a long URL.
    [InlineData("https://example.com/a\u200Bb\u00ADc", "https://example.com/abc", HiddenCharacters)]
    [InlineData("https://example.com/a\u2011b", "https://example.com/a-b", None)]
    // A full-width hyphen is a character of the address.
    [InlineData("https://example.com/a\uFF0Db?c=\uFF0D", "https://example.com/a%EF%BC%8Db?c=%EF%BC%8D", None)]
    // Browsers encode every sign and emoji.
    [InlineData("https://example.com/a\u2764b", "https://example.com/a%E2%9D%A4b", None)]
    [InlineData("https://example.com/\U0001F525\uFE0F/x?p=\u20AC5", "https://example.com/%F0%9F%94%A5%EF%B8%8F/x?p=%E2%82%AC5", None)]
    [InlineData("https://example.com/\U0001F468\u200D\U0001F469/x", "https://example.com/%F0%9F%91%A8%E2%80%8D%F0%9F%91%A9/x", HiddenCharacters)]
    [InlineData("https://example.com/\U00020BB7", "https://example.com/%F0%A0%AE%B7", None)]
    [InlineData("https://example.com/a\u200Cb", "https://example.com/ab", HiddenCharacters)]
    // A joiner is a part of Persian words.
    [InlineData("https://example.com/\u0646\u0631\u0645\u200C\u0627\u0641", "https://example.com/%D9%86%D8%B1%D9%85%E2%80%8C%D8%A7%D9%81", HiddenCharacters)]
    public void APathKeepsItsCharacters(string text, string expected, IndicatorHints hints)
    {
        Assert.Equal((Url, expected, hints), Assert.Single(Find(text)) is var url ? (url.Type, url.Normalized, url.Hints) : default);
        Assert.Equal((expected, hints), IndicatorScanner.Classify(text, PublicSuffixList.Bundled) is { } whole ? (whole.Normalized, whole.Hints) : default);
        Assert.Equal(expected, Assert.Single(Find(IndicatorText.Defang(text, PublicSuffixList.Bundled, false))).Normalized);
    }

    /// <summary>Text can follow a URL without a space. An emoji in the middle belongs to the path and one at the end to the text.</summary>
    [Theory]
    [InlineData("See https://example.com/a\u2764b now", "https://example.com/a%E2%9D%A4b")]
    [InlineData("https://example.com/offer\U0001F525\U0001F525!", "https://example.com/offer")]
    [InlineData("https://example.com/a.\u2764\uFE0F", "https://example.com/a")]
    [InlineData("https://example.com/\U0001F449\U0001F3FD now", "https://example.com/")]
    [InlineData("https://example.com/1\uFE0F\u20E3", "https://example.com/1")]
    [InlineData("\u2502https://example.com/a\u2502b\u2502", "https://example.com/a")]
    [InlineData("\u201Chttps://example.com/a\u201D\u2014seen", "https://example.com/a")]
    [InlineData("https://example.com/a\u2026", "https://example.com/a")]
    [InlineData("https://example.com/a\u65E5\u672C", "https://example.com/a")]
    [InlineData("https://example.com/a\U00020BB7", "https://example.com/a")]
    [InlineData("https://example.com/a\uD83D b", "https://example.com/a")]
    [InlineData("https://a.example/x\u2192https://b.example/y", "https://a.example/x https://b.example/y")]
    [InlineData("https://a.example/x\U0001F525\U0001F525https://b.example/y", "https://a.example/x https://b.example/y")]
    public void AUrlEndsWhereTheTextGoesOn(string text, string expected)
    {
        Assert.Equal(expected, string.Join(' ', Find(text).Select(one => one.Normalized)));
        Assert.Equal(expected, string.Join(' ', Find(IndicatorText.Defang(text, PublicSuffixList.Bundled, false)).Select(one => one.Normalized)));
    }

    [Fact]
    public void ALongUserPartDoesNotHideTheHost() =>
        Assert.EndsWith("@evil.com/x", Assert.Single(Find($"https://google.com&{new string('a', 5000)}@evil.com/x")).Normalized);

    /// <summary>An address must not disappear because the sentence goes on with words that also follow a version.</summary>
    [Theory]
    [InlineData("The loader connected to 203.0.113.5 and later to 198.51.100.7.", "IPv4:203.0.113.5 IPv4:198.51.100.7")]
    [InlineData("It contacts 45.33.32.156 and later downloads a payload", "IPv4:45.33.32.156")]
    [InlineData("It used 45.33.32.156 and later, after a week, another one", "IPv4:45.33.32.156")]
    [InlineData("Block 203.0.113.5 and older entries", "IPv4:203.0.113.5")]
    public void AddressesInFrontOfLaterStay(string text, string expected) => Assert.Equal(expected, Show(text));

    /// <summary>A part of a name is another name. A block list must not get it.</summary>
    [Theory]
    [InlineData("see \U0001D41Evil.com", "Domain:evil.com")]
    [InlineData("see evil.com\u00B2, and evil.com\u2460.", "Domain:evil.com Domain:evil.com")]
    [InlineData("\U0001F449evil.com", "Domain:evil.com")] // A pointing hand is no letter.
    [InlineData("\U0001F174vil.com http://\U0001F174vil.com/x http://pay\U0001F174.com/", "")] // No plain form exists for this E.
    [InlineData("\U00020BB7\u91CE\u5BB6.jp \U00020BB7a@b.com", "")] // An ideograph with two characters.
    [InlineData("http://\u2460\u2461\u2466.\u24EA.\u24EA.\u2460", "")]
    public void UnreadableLettersNeverLeaveHalfAName(string text, string expected) => Assert.Equal(expected, Show(text));

    [Theory]
    [InlineData("evil[.]example.com")]
    [InlineData("evil(.)example(.)com")]
    [InlineData("evil{.}example{.}com")]
    [InlineData("evil[dot]example[DOT]com")]
    [InlineData("evil(dot)example(dot)com")]
    [InlineData("evil [.] example [.] com")]
    [InlineData("evil[.example.com")]
    [InlineData("evil.]example.com")]
    [InlineData("evil[.example].com")]
    [InlineData("evil\\.example\\.com")]
    [InlineData("evil[ . ]example.com")]
    [InlineData("evil\u3002example\u3002com")]
    public void CommonDefangingStyles(string text)
    {
        var found = Assert.Single(Find(text));
        Assert.Equal((Domain, "evil.example.com", text, text.Contains('\u3002')), (found.Type, found.Normalized, found.Value, !found.IsDefanged));
        Assert.Equal(text.Contains('\u3002') ? text : "evil.example.com", IndicatorText.Refang(text, PublicSuffixList.Bundled));
    }

    [Fact]
    public void AnIndicatorKeepsItsTextAndPlace()
    {
        const string text = "Seen: hxxp://a[.]example/x and\r\n CVE-2026-31337.";
        var found = Find(text);
        Assert.Equal(["hxxp://a[.]example/x", "CVE-2026-31337"], found.Select(one => one.Value));
        Assert.All(found, one => Assert.Equal(one.Value, text.Substring(one.Offset, one.Value.Length)));
        Assert.Equal([true, false], found.Select(one => one.IsDefanged));
        Assert.Equal(NonPublicHost, found[0].Hints);
    }

    [Theory]
    [InlineData("p\u0430ypal.com", "xn--pypal-4ve.com", InternationalName | MixedScripts)] // Cyrillic a.
    [InlineData("b\u00fccher.example", "xn--bcher-kva.example", InternationalName | NonPublicHost)]
    [InlineData("xn--bcher-kva.example", "xn--bcher-kva.example", InternationalName | NonPublicHost)]
    [InlineData("exa\u00admple.com", "example.com", HiddenCharacters)]
    [InlineData("ex\u202eample.com", "example.com", HiddenCharacters)]
    [InlineData("\uff45\uff58ample\uff0ecom", "example.com", None)]
    [InlineData("\u4f8b\u3048.jp", "xn--r8jz45g.jp", InternationalName)]
    public void NamesThatDeceiveTheEye(string text, string normalized, IndicatorHints hints)
    {
        var found = Assert.Single(Find(text));
        Assert.Equal((normalized, hints), (found.Normalized, found.Hints));
    }

    [Theory]
    [InlineData("First.Last+tag@Example.COM", "first.last+tag@example.com")]
    [InlineData("a[@]example[.]com", "a@example.com")]
    [InlineData("a(at)example(dot)com", "a@example.com")]
    [InlineData("mailto:a@example.com?subject=x", "a@example.com")]
    [InlineData("<a@b\u00fccher.example>", "a@xn--bcher-kva.example")]
    [InlineData("a@corp.internalname", "a@corp.internalname")]
    [InlineData("login='a@example.com' failed", "a@example.com")]
    [InlineData("From: 'a@example.com'", "a@example.com")]
    [InlineData("-a@example.com", "a@example.com")]
    [InlineData("o'brien@example.com", "o'brien@example.com")]
    [InlineData("It said...ana@example.com", "ana@example.com")]
    [InlineData("It said....'ana'@example.com", "ana'@example.com")]
    // The address of a bounce contains the one of the reader.
    [InlineData("bounce+ana=example.com@list.example.com", "bounce+ana=example.com@list.example.com")]
    [InlineData("Return-Path: <bounces-123-ana=EXAMPLE.com@list.example.com>", "bounces-123-ana=example.com@list.example.com")]
    [InlineData("smtp.mailfrom=news-bounces+ana.lopez=example.co.uk@list.example.com;", "news-bounces+ana.lopez=example.co.uk@list.example.com")]
    [InlineData("bounce+ana=example[.]com[@]list[.]example[.]com", "bounce+ana=example.com@list.example.com")]
    [InlineData("from='SRS0=a+/1=CD=example.com=ana@relay.example.com'", "srs0=a+/1=cd=example.com=ana@relay.example.com")]
    [InlineData("smtp.mailfrom=prvs=1234567890=ana@example.com", "prvs=1234567890=ana@example.com")]
    // In logs and queries it stands behind a key.
    [InlineData("user=ana@example.com", "ana@example.com")]
    [InlineData("user=jin.kim@example.com", "jin.kim@example.com")]
    [InlineData("name=Ana+Lopez&email=wei.li@example.com", "wei.li@example.com")]
    [InlineData("bounce+1=ana@example.com", "ana@example.com")]
    [InlineData("x=srs0=ana@example.com", "srs0=ana@example.com")]
    [InlineData("|ana@example.com|", "ana@example.com")]
    public void EmailAddresses(string text, string expected) => Assert.Equal("Email:" + expected, Show(text));

    [Fact]
    public void ALongUserNameIsNoEmailAddress()
    {
        // The first one has 64 characters in front of the at sign.
        string name = new('a', 45);
        Assert.Equal($"Email:bounce+{name}=example.com@list.example.com", Show($"bounce+{name}=example.com@list.example.com"));
        Assert.Equal("Domain:example.com Domain:list.example.com", Show($"bounce+a{name}=example.com@list.example.com"));
        Assert.Equal("Domain:example.com Domain:list.example.com", Show($"SRS0={name}=example.com=ana@list.example.com"));
    }

    /// <summary>RFC 5322 allows these signs in a user name. In running text they usually separate values.</summary>
    [Theory]
    [InlineData("user=ana@example.com", "user=ana@example.com")]
    [InlineData("a$b/c^d`e{f|g}@Example.com", "a$b/c^d`e{f|g}@example.com")]
    [InlineData("HOST01$@example.com", "host01$@example.com")]
    [InlineData("$alerts@example.com", "$alerts@example.com")]
    [InlineData("/alerts@example.com", "/alerts@example.com")]
    [InlineData("/S=Ana/GD=5/@example.com", "/s=ana/gd=5/@example.com")]
    [InlineData("=ana@example.com", "=ana@example.com")]
    [InlineData("^ana@example.com", "^ana@example.com")]
    [InlineData("{ana@example.com", "{ana@example.com")]
    [InlineData("|ana@example.com", "|ana@example.com")]
    [InlineData("}ana@example.com", "}ana@example.com")]
    [InlineData("#ana@example.com", "#ana@example.com")]
    [InlineData("example.com/a?u=ana@example.com", "http://example.com/a?u=ana@example.com")]
    [InlineData("*@example.com", null)]
    [InlineData("a*@example.com", null)]
    [InlineData("login?u=ana@example.com", null)]
    [InlineData("'ana@example.com", null)]
    [InlineData("`ana@example.com", null)]
    [InlineData("\u201Cana@example.com", null)]
    [InlineData("-ana@example.com", null)]
    [InlineData("//ana@example.com", null)]
    [InlineData("<ana@example.com", null)]
    [InlineData("a=b@example.com.", null)]
    [InlineData("a=b@example.com;c=d@example.com", null)]
    [InlineData("a=b @example.com", null)]
    [InlineData("a==@localhost", null)]
    public void ATextOfItsOwnCanHaveEverySignInTheUserName(string text, string? expected) =>
        Assert.Equal(expected, IndicatorScanner.Classify(text, PublicSuffixList.Bundled)?.Normalized);

    /// <summary>Refang takes the spaces around a dot away, so the value is still one indicator.</summary>
    [Theory]
    [InlineData("example [.] com?x=1", "http://example.com/?x=1")]
    [InlineData("example [.] com:8080", "http://example.com:8080/")]
    [InlineData("example[ . ]com#a", "http://example.com/#a")]
    [InlineData("a=b [@] example [.] com", "a=b@example.com")]
    [InlineData("server [.] corp", "server.corp")]
    [InlineData("example [.] com ?x=1", null)]
    [InlineData("example [.] com or example [.] org", null)]
    [InlineData("http://example.com%EF%BC%8Fa/x", null)]
    public void SpacesAroundADefangedDotAreNoWords(string text, string? expected) =>
        Assert.Equal(expected, IndicatorScanner.Classify(text, PublicSuffixList.Bundled)?.Normalized);

    /// <summary>RFC 5322 has no such names. The host is still worth a look.</summary>
    [Theory]
    [InlineData("first..last@example.com", "Domain:example.com")]
    [InlineData("first.@example.com", "Domain:example.com")]
    [InlineData("a..b...c@example.com", "Email:c@example.com")]
    public void DotsInTheWrongPlaceMakeNoEmailAddress(string text, string expected)
    {
        Assert.Equal(expected, Show(text));
        Assert.Null(IndicatorScanner.Read(Email, text, PublicSuffixList.Bundled));
    }

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("169.254.10.1", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("198.51.100.1", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("1.1.1.1", false)]
    [InlineData("fd00::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("2606:4700:4700::1111", false)]
    [InlineData("http://localhost:8080/", true)]
    [InlineData("http://10.0.0.1/", true)]
    [InlineData("http://example.com/", false)]
    [InlineData("server.local", true)]
    // Two addresses of the first block and some networks of the last one are reachable.
    [InlineData("192.0.0.0/24", false)]
    [InlineData("192.0.0.8/30", false)]
    [InlineData("192.0.0.9", false)]
    [InlineData("192.0.0.8", true)]
    [InlineData("192.0.0.128/25", true)]
    [InlineData("2001::/23", false)]
    [InlineData("2001:20::/27", false)]
    [InlineData("2001:20::/29", false)]
    [InlineData("2001:10::/28", true)]
    // Two blocks of the registry form these ranges.
    [InlineData("224.0.0.0/3", true)]
    [InlineData("192.0.0.0/2", false)]
    [InlineData("::1/127", true)]
    [InlineData("::1/126", false)]
    [InlineData("100::/63", true)]
    [InlineData("100::/62", false)]
    public void NonPublicHostsAreMarked(string text, bool expected) =>
        Assert.Equal(expected, Assert.Single(Find(text)).Hints.HasFlag(NonPublicHost));

    /// <summary>The check looks at one block at a time, so the list must have the larger one.</summary>
    [Fact]
    public void NoTwoBlocksFormALargerOne() =>
        Assert.Equal(IpNetwork.NonPublic.Length, IpNetwork.NonPublic.DistinctBy(static one => one.Truncate(one.Prefix - 1)).Count());

    [Fact]
    public void HashesUseTheirLength()
    {
        string hex = string.Concat(Enumerable.Repeat("0123456789abcdef", 5));
        Assert.Equal($"Md5:{hex[..32]} Sha1:{hex[..40]} Sha256:{hex[..64]}", Show($"{hex[..32]} {hex[..40].ToUpperInvariant()} {hex[..64]} {hex[..33]} {hex}"));
        Assert.Equal("", Show("g" + hex[..31]));
    }

    [Theory]
    [InlineData("CVE-1999-0001", "CVE-1999-0001")]
    [InlineData("CVE-2026-10000", "CVE-2026-10000")]
    [InlineData("cve-2026-1234567", "CVE-2026-1234567")]
    [InlineData("CVE\u20132026\u201312345", "CVE-2026-12345")]
    [InlineData("T1566", "T1566")]
    [InlineData("T1566.001.", "T1566.001")]
    [InlineData("T1566.", "T1566")]
    [InlineData("T1566/T0817", "T1566 T0817")]
    public void Identifiers(string text, string expected) => Assert.Equal(expected.Split(' '), Find(text).Select(one => one.Normalized));

    public static TheoryData<string, string> Hostile => new()
    {
        { "dots", new string('.', 1_000_000) },
        { "brackets", string.Concat(Enumerable.Repeat("[.", 500_000)) },
        { "closed brackets", string.Concat(Enumerable.Repeat("[.]", 333_333)) },
        { "at signs", new string('@', 1_000_000) },
        { "emails", string.Concat(Enumerable.Repeat("a@", 500_000)) },
        { "long local part", new string('a', 999_990) + "@a.com" },
        { "schemes", string.Concat(Enumerable.Repeat("http://", 140_000)) },
        { "schemes with users", string.Concat(Enumerable.Repeat("http://a:", 110_000)) },
        { "urls with commas", string.Concat(Enumerable.Repeat("http://a.com/,", 70_000)) },
        { "one label", new string('a', 1_000_000) },
        { "short labels", string.Concat(Enumerable.Repeat("a.", 500_000)) },
        { "numbers", string.Concat(Enumerable.Repeat("1.", 500_000)) },
        { "digits", new string('1', 1_000_000) },
        { "colons", new string(':', 1_000_000) },
        { "IPv6 groups", string.Concat(Enumerable.Repeat("a:", 500_000)) },
        { "addresses with slashes", string.Concat(Enumerable.Repeat("1.1.1.1/", 125_000)) },
        { "invisible", "a" + new string('\u200B', 999_990) + ".com" },
        { "invisible names", string.Concat(Enumerable.Repeat("a\u200B.com ", 160_000)) },
        { "ideographs", string.Concat(Enumerable.Repeat("\u4f8ba.", 330_000)) },
        { "open parentheses", "http://a.com/" + new string('(', 999_980) },
        { "percent signs", "http://a.com/" + new string('%', 999_980) },
        { "dot segments", "http://a.com" + string.Concat(Enumerable.Repeat("/..", 333_000)) },
        { "user parts", string.Concat(Enumerable.Repeat("http://a,(", 100_000)) },
        { "long user part", "http://a.com" + new string(',', 999_970) + "@b.com" },
        { "inner urls", "http://a.com/" + string.Concat(Enumerable.Repeat("http://a.", 110_000)) },
        { "inner urls without a scheme in front", string.Concat(Enumerable.Repeat("a.com/http://b.com,", 50_000)) },
        { "bold letters", string.Concat(Enumerable.Repeat("\U0001D41E.", 330_000)) },
        { "circled digits", string.Concat(Enumerable.Repeat("\u2460.", 500_000)) },
        { "labels", string.Concat(Enumerable.Repeat("c:1::", 200_000)) },
        { "surrogates", new string('\uD800', 1_000_000) },
    };

    [Theory, MemberData(nameof(Hostile))]
    public void TimeGrowsWithTheLengthOnly(string name, string text)
    {
        var watch = Stopwatch.StartNew();
        string safe = IndicatorText.Defang(text, PublicSuffixList.Bundled, includeUncertain: true);
        IndicatorText.Refang(safe, PublicSuffixList.Bundled);
        IndicatorScanner.Classify(text, PublicSuffixList.Bundled);
        // A quadratic step needs more than ten minutes for a million characters. The limit leaves room for a busy build machine.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"{name}: {watch.Elapsed}");
    }

    [Fact]
    public void TooLongTextIsRejectedWithoutQuotingIt()
    {
        var error = Assert.Throws<ArgumentException>(() => Find(new string('q', SourceText.MaxLength + 1)));
        Assert.Contains("4000001", error.Message);
        Assert.DoesNotContain("qq", error.Message);
        Assert.Contains("4000001", Assert.Throws<ArgumentException>(() => Find(new string('\u200B', SourceText.MaxLength + 1))).Message);
        Assert.Contains("8000001", Assert.Throws<ArgumentException>(() => Find(string.Concat(Enumerable.Repeat("a[.]", SourceText.MaxLength / 2)) + "a")).Message);
    }

    [Theory]
    [InlineData("1.1.1.1 ", 7_000_000)]
    [InlineData("::1 ", 8_000_000)]
    [InlineData("::1 \u200B", 7_200_000)]
    [InlineData("\U0001D7CF:\U0001D7CF:\U0001D7CF:\U0001D7CF:\U0001D7CF:\U0001D7CF:\U0001D7CF:\U0001D7CF ", 6_333_324)] // Bold digits have two characters.
    public void RefangReadsTheLongestTextThatDefangWrites(string piece, int length)
    {
        string text = string.Concat(Enumerable.Repeat(piece, SourceText.MaxLength / piece.Length)).PadRight(SourceText.MaxLength);
        string safe = IndicatorText.Defang(text, PublicSuffixList.Bundled, includeUncertain: false);
        Assert.Equal(length, safe.Length);
        // Without the values, because a failure would print them.
        Assert.True(text == IndicatorText.Refang(safe, PublicSuffixList.Bundled));
        Assert.Equal(SourceText.MaxLength / piece.Length, Find(safe).Count());
        Assert.Throws<ArgumentException>(() => IndicatorText.Refang(safe + "a", PublicSuffixList.Bundled));
    }

    /// <summary>Nothing grows more than the host of a URL inside another one, because it does not have to be valid.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("a[ dot ]com ")]
    public void RefangReadsALongRunOfDots(string known)
    {
        const string start = "http://a.com/http://a";
        string text = string.Concat(Enumerable.Repeat(known, 500_000));
        text += start + new string('.', SourceText.MaxLength - 500_000 * known.Replace("[ dot ]", ".").Length - start.Length - 1) + "a";
        string safe = IndicatorText.Defang(text, PublicSuffixList.Bundled, includeUncertain: false);
        Assert.InRange(safe.Length, known.Length == 0 ? 11_999_900 : 8_000_001, SourceText.MaxDefanged);
        string live = IndicatorText.Refang(safe, PublicSuffixList.Bundled);
        Assert.True(live == text.Replace("[ dot ]", "."));
        Assert.Throws<ArgumentException>(() => IndicatorText.Refang(safe + "a", PublicSuffixList.Bundled));
    }

    [Fact]
    public void RandomTextNeverFails()
    {
        // Every piece can be next to every other one. A fixed seed makes a failure repeatable.
        string[] pieces = ["http", "hxxp", "://", ":", "/", "\\", ".", "[.]", "[", "]", "(", ")", "{", "@", "[@]", "%", "%25", "%zz", "1", "0x", "255", "a", "com", "zip",
            "example", "::", "fe80", "-", "_", "CVE-", "2026-", "T1566", " ", "\n", "\u200B", "\u4f8b", "\u0430", "\uD83D", "\uDE00", "\u3002", "\0", "xn--", "*", "?", "#", ",", "'",
            // Whole values, so that a URL without a scheme often contains another indicator.
            "\uFF1A", "\uFF0E", "\uFF20", "\uFF0F", "\uFF41", "ftp", "ftp\uFF1A//", "[\uFF1A]", "[\uFF0E]",
            "evil.com/", "evil[.]com/", "user@example.com", "https://a.example/", "hxxps://a[.]example/", "2001:db8::5", "203.0.113.5", "203.0.113.5/", ";", "&", " and later", "\U0001D41E", "\u2460", "\U00020BB7"];
        var random = new Random(163);
        for (int i = 0; i < 30_000; i++)
        {
            string text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => pieces[random.Next(pieces.Length)]));
            var found = Find(text, includeUncertain: true);
            int end = 0;
            foreach (var one in found)
            {
                Assert.True(one.Offset >= end && one.Value.Length > 0, text);
                Assert.Equal(one.Value, text.Substring(one.Offset, one.Value.Length));
                end = one.Offset + one.Value.Length;
            }
            // Defanging a live text can be undone and hides no indicator.
            string live = IndicatorText.Refang(text, PublicSuffixList.Bundled);
            string safe = IndicatorText.Defang(live, PublicSuffixList.Bundled, includeUncertain: true);
            if (!Find(live, true).Any(one => one.IsDefanged) && IndicatorScanner.Classify(live, PublicSuffixList.Bundled) is not { IsDefanged: true })
                Assert.Equal(live, IndicatorText.Refang(safe, PublicSuffixList.Bundled));
            NormalizeTwice(text);
        }
    }

    // Normalizing a normalized value changes nothing.
    private static void NormalizeTwice(string text)
    {
        if (IndicatorScanner.Classify(text, PublicSuffixList.Bundled) is { } one)
        {
            var again = IndicatorScanner.Classify(one.Normalized, PublicSuffixList.Bundled);
            Assert.True(again?.Normalized == one.Normalized && again.Type == one.Type, $"{text} | {one.Normalized} | {again?.Normalized}");
        }
    }
}
