using System.Activities;
using System.Data;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Super.SecOps.Activities.Tests;

public sealed class ActivityTests
{
    private const string Text = "hxxp://evil[.]example/a, 10.0.0.1, setup.zip, example.com and example.com";

    [Fact]
    public void ExtractIocsReturnsAnArrayAndATable()
    {
        var outputs = Make.Run(new ExtractIocs { Text = Text });
        var indicators = Assert.IsType<Indicator[]>(outputs["Indicators"]);
        Assert.Equal(["http://evil.example/a", "10.0.0.1", "example.com"], indicators.Select(one => one.Normalized));
        var table = Assert.IsType<DataTable>(outputs["Table"]);
        Assert.Equal(["Type", "Value", "Normalized", "Offset", "IsDefanged", "Hints"], table.Columns.Cast<DataColumn>().Select(one => one.ColumnName));
        Assert.Equal(["Url", "hxxp://evil[.]example/a", "http://evil.example/a", 0, true, "NonPublicHost"], table.Rows[0].ItemArray);
        Assert.Equal(3, table.Rows.Count);
    }

    [Fact]
    public void ExtractIocsFiltersAsAsked()
    {
        Assert.Equal(["example.com"], Values(new ExtractIocs { Text = Text, ExcludeNonPublic = true }));
        Assert.Equal(5, Values(new ExtractIocs { Text = Text, IncludeDuplicates = true, IncludeUncertain = true }).Length);
        Assert.Empty(Values(new ExtractIocs { Text = new InArgument<string>((string)null!) }));

        static string[] Values(ExtractIocs activity) => [.. ((Indicator[])Make.Run(activity)["Indicators"]).Select(one => one.Normalized)];
    }

    [Fact]
    public void DefangAndRefangReturnTheText()
    {
        Assert.Equal("Go to hxxp://example[.]com/ now", Make.Run(new DefangIndicators { Text = "Go to http://example.com/ now" })["Result"]);
        Assert.Equal("run setup.zip", Make.Run(new DefangIndicators { Text = "run setup.zip" })["Result"]);
        Assert.Equal("run setup[.]zip", Make.Run(new DefangIndicators { Text = "run setup.zip", IncludeUncertain = true })["Result"]);
        Assert.Equal("Go to http://example.com/ now", Make.Run(new RefangIndicators { Text = "Go to hxxp://example[.]com/ now" })["Result"]);
        Assert.Equal("", Make.Run(new DefangIndicators { Text = new InArgument<string>((string)null!) })["Result"]);
        Assert.Equal("", Make.Run(new RefangIndicators { Text = new InArgument<string>((string)null!) })["Result"]);
    }

    [Theory]
    [InlineData("hxxps://Shop[.]Example[.]co[.]uk:443/a/../b?q=1#top", "https://shop.example.co.uk/b?q=1#top", "shop.example.co.uk", "example.co.uk")]
    [InlineData("victim.github.io", "http://victim.github.io/", "victim.github.io", "victim.github.io")]
    [InlineData(" http://203.0.113.5/x y ", "http://203.0.113.5/x%20y", "203.0.113.5", "")]
    [InlineData("http://[2001:db8::1]/", "http://[2001:db8::1]/", "2001:db8::1", "")]
    [InlineData("2001:db8::1", "http://[2001:db8::1]/", "2001:db8::1", "")]
    [InlineData("http://intranet/", "http://intranet/", "intranet", "")]
    [InlineData("example.com", "http://example.com/", "example.com", "example.com")]
    [InlineData("example[.]com/", "http://example.com/", "example.com", "example.com")]
    [InlineData("example.com:8080", "http://example.com:8080/", "example.com", "example.com")]
    [InlineData("example.com:8080/", "http://example.com:8080/", "example.com", "example.com")]
    [InlineData("example.com?x=1", "http://example.com/?x=1", "example.com", "example.com")]
    [InlineData("203.0.113.5/", "http://203.0.113.5/", "203.0.113.5", "")]
    [InlineData("203.0.113.5:4444", "http://203.0.113.5:4444/", "203.0.113.5", "")]
    [InlineData("[2001:db8::1]:443", "http://[2001:db8::1]:443/", "2001:db8::1", "")]
    [InlineData("localhost:8080/x", "http://localhost:8080/x", "localhost", "")]
    [InlineData("http://server.local/", "http://server.local/", "server.local", "")]
    [InlineData("http://api.shop.internal:0/", "http://api.shop.internal:0/", "api.shop.internal", "")]
    [InlineData("http://server.nosuchtld/", "http://server.nosuchtld/", "server.nosuchtld", "server.nosuchtld")]
    [InlineData("evil.com/login?email=victim@contoso.com", "http://evil.com/login?email=victim@contoso.com", "evil.com", "evil.com")]
    [InlineData("ht\ntp://example.com/a\tb", "http://example.com/ab", "example.com", "example.com")]
    public void NormalizeUrlDescribesTheHost(string url, string normalized, string host, string domain)
    {
        var outputs = Make.Run(new NormalizeUrl { Url = url });
        Assert.Equal((true, normalized, host, domain), (outputs["IsValid"], outputs["NormalizedUrl"], outputs["Host"], outputs["RegistrableDomain"]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("see http://example.com/")]
    [InlineData("a@example.com")]
    [InlineData("203.0.113.0/24")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://exa mple.com/")]
    [InlineData("CONTOSO.COM\\user")]
    [InlineData("203.0.113.5:443/tcp")]
    [InlineData("203.0.113.5:99999")]
    [InlineData("example.com:")]
    [InlineData("12:30")]
    public void NormalizeUrlRejectsOtherText(string url)
    {
        var outputs = Make.Run(new NormalizeUrl { Url = url });
        Assert.Equal((false, "", "", ""), (outputs["IsValid"], outputs["NormalizedUrl"], outputs["Host"], outputs["RegistrableDomain"]));
    }

    [Fact]
    public void NormalizeUrlCanRemoveTheFragment()
    {
        Assert.Equal("http://example.com/a", Make.Run(new NormalizeUrl { Url = "http://example.com/a#b", RemoveFragment = true })["NormalizedUrl"]);
        Assert.Equal("http://example.com/a", Make.Run(new NormalizeUrl { Url = "http://example.com/a", RemoveFragment = true })["NormalizedUrl"]);
    }

    [Theory]
    [InlineData(" evil[.]example ", IndicatorType.Domain)]
    [InlineData("evil [.] example [.] com", IndicatorType.Domain)]
    [InlineData("setup.zip", IndicatorType.Domain)]
    [InlineData("server.corp", IndicatorType.Domain)]
    [InlineData("t1566.001", IndicatorType.AttackTechnique)]
    [InlineData("example.com/path", IndicatorType.Url)]
    [InlineData("203.0.113.5", IndicatorType.IPv4)]
    [InlineData("203.0.113.5:80", IndicatorType.Url)]
    [InlineData("evil.com/login?email=victim@contoso.com", IndicatorType.Url)]
    [InlineData("203.0.113.0/240", null)]
    [InlineData("see example.com", null)]
    [InlineData("example.com example.net", null)]
    [InlineData("kernel32.dll", null)]
    [InlineData("hello", null)]
    [InlineData("", null)]
    public void ClassifyIndicatorReadsTheWholeText(string value, IndicatorType? type)
    {
        var outputs = Make.Run(new ClassifyIndicator { Value = value });
        Assert.Equal(type is not null, outputs["IsIndicator"]);
        Assert.Equal(type, (outputs["Indicator"] as Indicator)?.Type);
    }

    [Fact]
    public void AMissingListFileFailsTheActivity() =>
        Assert.Throws<FileNotFoundException>(() => Make.Run(new ExtractIocs { Text = "x", SuffixListPath = Path.Combine(Path.GetTempPath(), "missing.dat") }));

    /// <summary>
    /// The assembly starts no program, reads no XML and loads no native library. Its only network classes are those for the TLS
    /// handshake of Get Server Certificate. ServerCertificateTests checks that no other class calls them.
    /// </summary>
    [Fact]
    public void TheAssemblyHasNoOtherWayOut()
    {
        using var reader = new PEReader(File.OpenRead(typeof(ExtractIocs).Assembly.Location));
        var metadata = reader.GetMetadataReader();
        var types = metadata.TypeReferences.Select(metadata.GetTypeReference)
            .Select(one => $"{metadata.GetString(one.Namespace)}.{metadata.GetString(one.Name)}").ToList();
        Assert.Contains("System.IO.StreamReader", types);
        Assert.Equal(["System.Net.IPAddress", "System.Net.Security.RemoteCertificateValidationCallback", "System.Net.Security.SslClientAuthenticationOptions",
            "System.Net.Security.SslPolicyErrors", "System.Net.Security.SslStream", "System.Net.Security.TlsCipherSuite", "System.Net.Sockets.AddressFamily",
            "System.Net.Sockets.NetworkStream", "System.Net.Sockets.SocketException", "System.Net.Sockets.TcpClient"],
            types.Where(one => one.StartsWith("System.Net.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(types, one => one is "System.Diagnostics.Process" or "System.Uri" or "System.Runtime.InteropServices.DllImportAttribute"
            || one.StartsWith("System.Xml.", StringComparison.Ordinal));
        Assert.DoesNotContain(metadata.AssemblyReferences.Select(one => metadata.GetString(metadata.GetAssemblyReference(one).Name)),
            one => one.StartsWith("Super.", StringComparison.Ordinal));
        Assert.All(metadata.MethodDefinitions, one => Assert.False(metadata.GetMethodDefinition(one).Attributes.HasFlag(MethodAttributes.PinvokeImpl)));
    }
}
