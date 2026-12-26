using System.Data;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Super.SecOps.Activities.Tests;

/// <summary>Reading a certificate, the Windows store and the table with the days that are left.</summary>
public sealed class CertificateTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NamesHaveDnsNamesAndAddressesOnly()
    {
        var names = new SubjectAlternativeNameBuilder();
        names.AddEmailAddress("ops@shop.example");
        names.AddDnsName("shop.example");
        names.AddUri(new Uri("https://shop.example/"));
        names.AddIpAddress(IPAddress.Parse("2001:db8::1"));
        names.AddDnsName("*.shop.example");
        using var certificate = Elliptic(names.Build());
        var info = CertificateReader.Read(certificate, "file", DateTime.UtcNow);
        Assert.Equal(["shop.example", "2001:db8::1", "*.shop.example"], info.Names);
        Assert.Equal(("ECC", 256, "sha256ECDSA"), (info.KeyAlgorithm, info.KeySize, info.SignatureAlgorithm));
        Assert.True(info.HasPrivateKey);
        Assert.Equal(("", ""), (info.Protocol, info.CipherSuite));
    }

    /// <summary>For a certificate like this, GetECDsaPublicKey of X509Certificate2 returns null.</summary>
    [Fact]
    public void AKeyThatIsOnlyForKeyAgreementHasItsSize()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP521);
        var request = new CertificateRequest("CN=Agreement", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyAgreement, true));
        using var certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForECDsa(key),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), [1]);
        var info = CertificateReader.Read(certificate, "file", DateTime.UtcNow);
        Assert.Equal(("ECC", 521), (info.KeyAlgorithm, info.KeySize));
    }

    [Theory]
    [InlineData("")]
    [InlineData("30")]
    [InlineData("3082FFFF")]
    [InlineData("300387")]
    [InlineData("3005870301020300")]
    public void ADamagedExtensionHasNoNames(string bytes)
    {
        using var certificate = Elliptic(new X509Extension("2.5.29.17", Convert.FromHexString(bytes), false));
        var info = CertificateReader.Read(certificate, "file", DateTime.UtcNow);
        Assert.Empty(info.Names);
        Assert.False(info.IsValid);
    }

    [Fact]
    public void ACertificateWithoutTheRobotsTrustIsNotValid()
    {
        using var certificate = TestCertificates.Server(null);
        var info = CertificateReader.Read(certificate, "file", DateTime.UtcNow);
        Assert.True(info.Problems.HasFlag(CertificateProblems.SelfSigned), info.ChainStatus);
        Assert.False(info.IsValid);
    }

    /// <summary>An authority that changes its key signs the new one with the old one. Both certificates have the same name.</summary>
    [Fact]
    public void ACertificateFromTheOldKeyOfTheSameNameIsNotSelfSigned()
    {
        using var old = TestCertificates.Authority("Root");
        using var renewed = TestCertificates.Renew(old);
        Assert.Equal(renewed.Subject, renewed.Issuer);
        var info = CertificateReader.Read(renewed, "file", DateTime.UtcNow);
        Assert.False(info.IsValid);
        Assert.False(info.Problems.HasFlag(CertificateProblems.SelfSigned), $"{info.Problems}. {info.ChainStatus}");

        info = CertificateReader.Read(old, "file", DateTime.UtcNow);
        Assert.True(info.Problems.HasFlag(CertificateProblems.SelfSigned), info.ChainStatus);
    }

    /// <summary>A list from a server can have the root and old issuers. The robot trusts none of them because of that.</summary>
    [Fact]
    public void TheIssuersAreChecked()
    {
        using var root = TestCertificates.Authority("Root");
        using var old = TestCertificates.Authority("Old issuer", root, -20, -1);
        using var certificate = TestCertificates.Server(old);
        var info = CertificateReader.Read(certificate, "server", DateTime.UtcNow, [old], [root]);
        Assert.Equal((CertificateProblems.IssuerNotInDate, false), (info.Problems, info.IsValid));
        Assert.Equal(["CN=shop.example", old.Subject, root.Subject], info.Chain);

        info = CertificateReader.Read(certificate, "server", DateTime.UtcNow, [old, root]);
        Assert.Equal((CertificateProblems.IssuerNotInDate | CertificateProblems.UntrustedRoot, false), (info.Problems, info.IsValid));
    }

    [Fact]
    public void ACertificateWithAWrongSignatureIsNotValid()
    {
        using var root = TestCertificates.Authority("Root");
        using var certificate = TestCertificates.Server(root);
        var bytes = certificate.RawData;
        bytes[^1] ^= 1;
        using var changed = TestCertificates.Load(bytes);
        var info = CertificateReader.Read(changed, "server", DateTime.UtcNow, [], [root]);
        Assert.NotEqual(CertificateProblems.None, info.Problems);
        Assert.False(info.IsValid);
    }

    /// <summary>A certificate can name a URL for its issuer. Its owner must not choose what the robot opens.</summary>
    [Fact]
    public void AMissingIssuerIsNotDownloaded()
    {
        var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        try
        {
            using var issuer = TestCertificates.Authority("Missing");
            using var certificate = TestCertificates.Server(issuer, issuerUrl: $"http://{web.LocalEndpoint}/issuer.cer");
            var info = CertificateReader.Read(certificate, "server", DateTime.UtcNow, []);
            Assert.Equal((CertificateProblems.IncompleteChain, "PartialChain"), (info.Problems, info.ChainStatus));
            Assert.False(web.Pending());
        }
        finally { web.Stop(); }
    }

    [Fact]
    public void TheStoreListKeepsTheOrderAndTellsWhichHaveAKey()
    {
        using var root = TestCertificates.Authority("Root");
        using var certificate = TestCertificates.Server(root);
        var list = GetCertificatesFromStore.Read([TestCertificates.Public(certificate), TestCertificates.Server(null, -9, -1)], @"LocalMachine\My", DateTime.UtcNow);
        Assert.Equal([(@"LocalMachine\My", certificate.Thumbprint, false), (@"LocalMachine\My", list[1].Sha1Thumbprint, true)],
            list.Select(one => (one.Source, one.Sha1Thumbprint, one.HasPrivateKey)));
        Assert.True(list[0].Problems.HasFlag(CertificateProblems.IncompleteChain), list[0].ChainStatus);
        Assert.True(list[1].Problems.HasFlag(CertificateProblems.Expired | CertificateProblems.SelfSigned), list[1].ChainStatus);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"\\server\My")]
    [InlineData("//server/My")]
    public void OnlyAStoreOfThisMachineIsAccepted(string store) =>
        Assert.StartsWith("Store must be the name", Assert.Throws<ArgumentException>(() => Make.Run(new GetCertificatesFromStore { Store = store })).Message);

    [Fact]
    public void AnUnknownLocationIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Make.Run(new GetCertificatesFromStore { Location = 0 }));

    /// <summary>Windows jobs create a store of their own. Other systems have no store, and an empty list would hide that.</summary>
    [Fact]
    public void TheStoreIsReadOnWindowsAndFailsElsewhere()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains("only on Windows", Assert.Throws<PlatformNotSupportedException>(() => Make.Run(new GetCertificatesFromStore())).Message);
            return;
        }
        string name = $"SuperTests-{Guid.NewGuid():N}";
        var step = new GetCertificatesFromStore { Location = StoreLocation.CurrentUser, Store = name };
        Assert.Contains(name, Assert.Throws<InvalidOperationException>(() => Make.Run(step)).Message);
        using var certificate = TestCertificates.Server(null);
        try
        {
            using (var store = new X509Store(name, StoreLocation.CurrentUser))
            {
                store.Open(OpenFlags.ReadWrite);
                store.Add(TestCertificates.Public(certificate));
            }
            var info = Assert.Single((CertificateInfo[])Make.Run(step)["Certificates"]);
            Assert.Equal(($@"CurrentUser\{name}", certificate.Thumbprint, false), (info.Source, info.Sha1Thumbprint, info.HasPrivateKey));
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"Software\Microsoft\SystemCertificates\{name}", throwOnMissingSubKey: false); }
    }

    [Fact]
    public void TheTableIsSortedAndCountsFullDays()
    {
        var (expiring, table) = CheckCertificateExpiry.Check(
            [Ends("later", 45), Ends("limit", 30), Ends("over", 30.01), Ends("today", 0.5), Ends("ended", -0.5), Ends("soon", 29.9)], 30, Now);
        Assert.Equal(["ended", "today", "soon", "limit"], expiring.Select(one => one.Source));
        Assert.Equal([("ended", -1, true), ("today", 0, true), ("soon", 29, true), ("limit", 30, true), ("over", 30, false), ("later", 45, false)],
            table.Rows.Cast<DataRow>().Select(row => ((string)row["Source"], (int)row["DaysLeft"], (bool)row["IsExpiring"])));
    }

    [Fact]
    public void TheTableHasOneColumnForEachFact()
    {
        var info = Ends("shop.example:443", 10) with
        {
            Subject = "CN=shop.example", Names = ["shop.example", "127.0.0.1"], Issuer = "CN=Issuer", KeyAlgorithm = "RSA", KeySize = 2048,
            SignatureAlgorithm = "sha256RSA", SerialNumber = "0A", Sha1Thumbprint = "AA", Sha256Thumbprint = "BB",
            Problems = CertificateProblems.Expired | CertificateProblems.WrongName, ChainStatus = "NotTimeValid"
        };
        var table = CheckCertificateExpiry.Check([info], 0, Now).Table;
        Assert.Equal(["Source", "Subject", "Names", "Issuer", "NotBefore", "NotAfter", "DaysLeft", "IsExpiring", "IsValid", "Problems", "ChainStatus",
            "KeyAlgorithm", "KeySize", "SignatureAlgorithm", "SerialNumber", "Sha1Thumbprint", "Sha256Thumbprint"],
            table.Columns.Cast<DataColumn>().Select(one => one.ColumnName));
        Assert.Equal(["shop.example:443", "CN=shop.example", "shop.example, 127.0.0.1", "CN=Issuer", info.NotBefore, info.NotAfter, 10, false, false,
            "Expired, WrongName", "NotTimeValid", "RSA", 2048, "sha256RSA", "0A", "AA", "BB"], table.Rows[0].ItemArray);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)table.Rows[0]["NotAfter"]).Kind);
    }

    [Fact]
    public void TheActivityTakesOneCertificateOrAList()
    {
        var (soon, later) = (Ends("soon", 5, DateTime.UtcNow), Ends("later", 60, DateTime.UtcNow));
        Assert.Equal([soon], Expiring(soon));
        Assert.Equal([soon], Expiring(new List<object> { later, soon }));
        Assert.Equal([soon, later], Expiring(new[] { later, soon }, 90));
        Assert.Empty(Expiring(Array.Empty<CertificateInfo>()));

        static CertificateInfo[] Expiring(object input, int days = 30) =>
            (CertificateInfo[])Make.Run(new CheckCertificateExpiry { Certificates = new(_ => input), WarningDays = days })["Expiring"];
    }

    [Fact]
    public void OtherInputsAreRejected()
    {
        foreach (object? input in new object?[] { null, "shop.example", 5, new object?[] { Ends("a", 1), null }, new[] { "shop.example" } })
            Assert.StartsWith("Certificates ", Assert.Throws<ArgumentException>(() =>
                Make.Run(new CheckCertificateExpiry { Certificates = new(_ => input!) })).Message);
        foreach (int days in new[] { -1, 36501 })
            Assert.Throws<ArgumentOutOfRangeException>(() => Make.Run(new CheckCertificateExpiry { Certificates = new(_ => Ends("a", 1, null)), WarningDays = days }));
    }

    private static CertificateInfo Ends(string source, double days, DateTime? now = null) =>
        new() { Source = source, NotBefore = (now ?? Now).AddDays(-100), NotAfter = (now ?? Now).AddDays(days) };

    private static X509Certificate2 Elliptic(X509Extension extension)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Elliptic", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(extension);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
