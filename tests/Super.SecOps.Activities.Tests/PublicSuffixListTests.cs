using System.Text.RegularExpressions;
using Xunit;

namespace Super.SecOps.Activities.Tests;

public sealed class PublicSuffixListTests
{
    private static string? Registrable(string name, bool includePrivate = true) =>
        HostName.ToAscii(name) is { } ascii ? PublicSuffixList.Bundled.RegistrableDomain(ascii, includePrivate) : null;

    [Fact]
    public void OfficialTestVectorsPass()
    {
        // tests/test_psl.txt of github.com/publicsuffix/list, which is in the public domain.
        int count = 0;
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "test_psl.txt")))
        {
            var match = Regex.Match(line, @"^checkPublicSuffix\((null|'([^']*)'), (null|'([^']*)')\);");
            if (!match.Success)
                continue;
            count++;
            string? expected = match.Groups[4].Success ? HostName.ToAscii(match.Groups[4].Value) : null;
            Assert.True(expected == Registrable(match.Groups[2].Value), line);
        }
        Assert.True(count > 70, $"Only {count} vectors were read.");
    }

    [Theory]
    [InlineData("www.example.co.uk", "example.co.uk", "example.co.uk")]
    [InlineData("a.b.ck", "a.b.ck", "a.b.ck")]                   // *.ck
    [InlineData("b.ck", null, null)]
    [InlineData("www.ck", "www.ck", "www.ck")]                   // !www.ck
    [InlineData("x.city.kawasaki.jp", "city.kawasaki.jp", "city.kawasaki.jp")]
    [InlineData("x.shop.kawasaki.jp", "x.shop.kawasaki.jp", "x.shop.kawasaki.jp")]
    [InlineData("victim.github.io", "github.io", "victim.github.io")] // Private section.
    [InlineData("github.io", "github.io", null)]
    public void WildcardExceptionAndPrivateRules(string name, string? registry, string? customer)
    {
        Assert.Equal(registry, Registrable(name, includePrivate: false));
        Assert.Equal(customer, Registrable(name));
    }

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("a.b.ck", true)]
    [InlineData("example.nosuchsuffix", false)]
    [InlineData("example.example", false)]
    public void UnknownSuffixesAreNotListed(string name, bool listed) => Assert.Equal(listed, PublicSuffixList.Bundled.IsListed(name));

    [Fact]
    public void AFileReplacesTheBundledList()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Build("*.wild\n!open.wild\nbrandnew // comment", "host.brandnew"));
            var list = PublicSuffixList.Load(path);
            Assert.Same(list, PublicSuffixList.Load(path));
            Assert.Equal("a.brandnew", list.RegistrableDomain("www.a.brandnew", true));
            Assert.Equal("a.host.brandnew", list.RegistrableDomain("a.host.brandnew", true));
            Assert.Equal("open.wild", list.RegistrableDomain("a.open.wild", true));
            Assert.Single(ExtractIocs.Find("see shop.brandnew", list, false));
            Assert.Empty(ExtractIocs.Find("see shop.brandnew", PublicSuffixList.Bundled, false));

            File.WriteAllText(path, Build("other\nmore", "p.other"));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            Assert.Empty(ExtractIocs.Find("see shop.brandnew", PublicSuffixList.Load(path), false));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AWrongFileFailsClearly()
    {
        Assert.Throws<FileNotFoundException>(() => PublicSuffixList.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat")));
        string complete = Build("a", "b");
        Assert.Throws<InvalidDataException>(() => new PublicSuffixList(new StringReader("<html>Sign in</html>")));
        Assert.Throws<InvalidDataException>(() => new PublicSuffixList(new StringReader(complete[..(complete.Length / 2)])));
        Assert.Throws<InvalidDataException>(() => new PublicSuffixList(new StringReader("// ===BEGIN ICANN DOMAINS===\ncom\n// ===END ICANN DOMAINS===\n// ===BEGIN PRIVATE DOMAINS===\n// ===END PRIVATE DOMAINS===")));
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[10_000_001]);
            Assert.Contains("10000000", Assert.Throws<InvalidDataException>(() => PublicSuffixList.Load(path)).Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TheBundledFileKeepsItsNotice()
    {
        using var stream = typeof(ExtractIocs).Assembly.GetManifestResourceStream(PublicSuffixList.Resource)!;
        using var reader = new StreamReader(stream);
        string head = reader.ReadToEnd()[..2000];
        Assert.Contains("Mozilla Public", head);
        Assert.Contains("// VERSION: 20", head);
        Assert.InRange(PublicSuffixList.Bundled.Count, 9_000, 20_000);
    }

    private static string Build(string icann, string company) =>
        $"// ===BEGIN ICANN DOMAINS===\n{string.Concat(Enumerable.Range(0, 1000).Select(i => $"rule{i}\n"))}{icann}\n// ===END ICANN DOMAINS===\n"
        + $"// ===BEGIN PRIVATE DOMAINS===\n{company}\n// ===END PRIVATE DOMAINS===\n";
}
