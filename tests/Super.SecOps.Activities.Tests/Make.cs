using System.Activities;

namespace Super.SecOps.Activities.Tests;

internal static class Make
{
    /// <summary>A value of every supported type, with the value that Defang Indicators writes for it.</summary>
    internal static readonly (IndicatorType Type, string Value, string Defanged)[] EveryType =
    [
        (IndicatorType.IPv4, "203.0.113.5", "203[.]0[.]113[.]5"),
        (IndicatorType.IPv4, "203.0.113.0/24", "203[.]0[.]113[.]0/24"),
        (IndicatorType.IPv6, "2001:db8::5", "2001[:]db8[:][:]5"),
        (IndicatorType.IPv6, "::ffff:203.0.113.5", "[:][:]ffff[:]203[.]0[.]113[.]5"),
        (IndicatorType.IPv6, "2001:db8::/32", "2001[:]db8[:][:]/32"),
        (IndicatorType.IPv6, "fe80::1%eth0", "fe80[:][:]1%eth0"),
        (IndicatorType.Domain, "login.example.com", "login[.]example[.]com"),
        (IndicatorType.Domain, "setup.zip", "setup[.]zip"),
        (IndicatorType.Domain, "server.corp", "server[.]corp"),
        (IndicatorType.Url, "https://login.example.com:8443/a.php?b=c.d#e", "hxxps://login[.]example[.]com:8443/a.php?b=c.d#e"),
        (IndicatorType.Url, "HTTP://EXAMPLE.COM/", "HXXP://EXAMPLE[.]COM/"),
        (IndicatorType.Url, "Http://example.com/", "Http[:]//example[.]com/"),
        (IndicatorType.Url, "ftp://example.com/x", "ftp[:]//example[.]com/x"),
        (IndicatorType.Url, "http://[2001:db8::5]:80/", "hxxp://[2001[:]db8[:][:]5]:80/"),
        (IndicatorType.Url, "http://intranet/", "hxxp://intranet/"),
        (IndicatorType.Url, "http://user.name@example.com/", "hxxp://user[.]name[@]example[.]com/"),
        (IndicatorType.Email, "first.last@example.com", "first.last[@]example[.]com"),
        (IndicatorType.Md5, "0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef"),
        (IndicatorType.Sha1, "0123456789abcdef0123456789abcdef01234567", "0123456789abcdef0123456789abcdef01234567"),
        (IndicatorType.Sha256, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"),
        (IndicatorType.Cve, "CVE-2026-31337", "CVE-2026-31337"),
        (IndicatorType.AttackTechnique, "T1566.001", "T1566.001")
    ];

    internal static Indicator Indicator(string value) => IndicatorScanner.Classify(value, PublicSuffixList.Bundled)
        ?? throw new ArgumentException(value);

    internal static IDictionary<string, object> Run(Activity activity) => WorkflowInvoker.Invoke(activity);
}
