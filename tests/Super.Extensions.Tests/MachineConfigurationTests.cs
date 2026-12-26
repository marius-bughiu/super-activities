using System.Security.AccessControl;
using System.Text;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class MachineConfigurationTests
{
    [Fact]
    public void WorkflowTestsDoNotReadTheInstalledFile()
    {
        Assert.Same(MachineConfiguration.EmptySource, MachineConfiguration.Source);
        Assert.Empty(MachineConfiguration.Read());
    }

    [Fact]
    public void ReadsOneCaseInsensitiveSnapshotAndClosesTheStream()
    {
        var stream = Json("""
            {
                "Super.AppInsights.Enabled": true,
                "SUPER_DISABLED": false,
                "Super.Extensions.FailureThreshold": 7,
                "Super.AppInsights.InstrumentationKey": "asset:Monitoring",
                "SUPER_DISABLED_EXTENSIONS": "Example.Old"
            }
            """);
        var values = MachineConfiguration.Read(() => stream);
        Assert.False(stream.CanRead);
        Assert.Equal("true", values["super.appinsights.enabled"]);
        Assert.Equal("false", values["SUPER_DISABLED"]);
        Assert.Equal("7", values["Super.Extensions.FailureThreshold"]);
        Assert.Equal("asset:Monitoring", values["Super.AppInsights.InstrumentationKey"]);
        Assert.Equal("Example.Old", values["super_disabled_extensions"]);
        Assert.Empty(MachineConfiguration.Read(() => null));
    }

    [Theory]
    [InlineData("""{"a":1,"A":2}""")]
    [InlineData("""{"a":"value","a":"value"}""")]
    [InlineData("""{"a":null}""")]
    [InlineData("""{"a":[] }""")]
    [InlineData("""{"a":{} }""")]
    [InlineData("""{"a":1.25}""")]
    [InlineData("""{"a":9223372036854775808}""")]
    [InlineData("""{"":true}""")]
    [InlineData("""{"x ":true}""")]
    [InlineData("""{"with spaces":true}""")]
    [InlineData("""{"2bad":true}""")]
    [InlineData("""{"x\ny":true}""")]
    [InlineData("""["value"]""")]
    [InlineData("""{"Super":""")]
    public void RejectsAnInvalidDocumentWithoutReturningPartialSettings(string json) =>
        Assert.Throws<InvalidOperationException>(() => MachineConfiguration.Read(() => Json(json)));

    [Fact]
    public void NoFileErrorsContainPathsValuesOrInnerExceptions()
    {
        const string privateText = "synthetic-sensitive-input";
        var malformed = Assert.Throws<InvalidOperationException>(() =>
            MachineConfiguration.Read(() => Json($$"""{"{{privateText}}":1,"{{privateText}}":2}""")));
        var unreadable = Assert.Throws<InvalidOperationException>(() =>
            MachineConfiguration.Read(() => throw new UnauthorizedAccessException(privateText)));
        Assert.Equal(malformed.Message, unreadable.Message);
        Assert.DoesNotContain(privateText, malformed.ToString());
        Assert.DoesNotContain(privateText, unreadable.ToString());
        Assert.Null(malformed.InnerException);
        Assert.Null(unreadable.InnerException);
        Assert.Throws<OutOfMemoryException>(() => MachineConfiguration.Read(() => throw new OutOfMemoryException()));
    }

    [Fact]
    public void FileSizeLimitCountsBytesIncludingWhitespace()
    {
        var atLimit = "{}".PadRight(64 * 1024);
        Assert.Empty(MachineConfiguration.Read(() => Json(atLimit)));
        Assert.Throws<InvalidOperationException>(() => MachineConfiguration.Read(() => Json(atLimit + " ")));
    }

    [Fact]
    public void LogicalKeysUseTheSharedLengthAndCharacterRules()
    {
        Assert.True(MachineConfiguration.ValidKey("Vendor.Feature-a_b.42"));
        Assert.True(MachineConfiguration.ValidKey(new string('X', 160)));
        Assert.False(MachineConfiguration.ValidKey(new string('X', 161)));
        Assert.False(MachineConfiguration.ValidKey(null!));
    }

    [Fact]
    public void MissingFileIsOptionalWhileDirectoryAndLinkAreInvalid()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(temp.FullName, "settings.json");
            Assert.Null(MachineConfiguration.Open(file));
            Assert.Null(MachineConfiguration.Open(Path.Combine(temp.FullName, "missing", "settings.json")));
            var directory = temp.CreateSubdirectory("instead");
            Assert.Throws<InvalidDataException>(() => MachineConfiguration.Open(directory.FullName));
            if (!OperatingSystem.IsWindows())
            {
                File.CreateSymbolicLink(file, Path.Combine(temp.FullName, "missing"));
                Assert.Throws<InvalidDataException>(() => MachineConfiguration.Open(file));
            }
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void LinuxRequiresProtectedAncestorsRegularFilesAndVerifiedDescriptors()
    {
        if (!OperatingSystem.IsLinux()) return;
        MachineConfiguration.CheckLinux("/", directory: true);
        Assert.Throws<InvalidDataException>(() => MachineConfiguration.CheckLinux("/tmp", directory: true));
        Assert.Throws<InvalidDataException>(() => MachineConfiguration.CheckLinux("/dev/null"));
        Assert.Throws<InvalidDataException>(() => MachineConfiguration.CheckLinux("", descriptor: -1));
        // procfs exposes a root-owned regular file without depending on installed packages.
        using var stream = MachineConfiguration.Open("/proc/version");
        Assert.NotNull(stream);
    }

    [Fact]
    public void WindowsRequiresAdminOwnershipAndRestrictsParentReplacementAndFileWrites()
    {
        if (!OperatingSystem.IsWindows()) return;
        var security = new DirectorySecurity();
        foreach (var owner in new[] { "SY", "BA", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" })
        {
            security.SetSecurityDescriptorSddlForm($"O:{owner}G:SYD:P(D;;FW;;;BU)(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;BU)");
            Assert.True(MachineConfiguration.Protected(security, ancestor: false));
        }
        security.SetSecurityDescriptorSddlForm("O:BUG:SYD:P(A;;FR;;;BU)");
        Assert.False(MachineConfiguration.Protected(security, ancestor: false));
        security.SetSecurityDescriptorSddlForm("O:SYG:SYD:P(A;OICIIO;FA;;;BU)(A;;0x4;;;BU)");
        Assert.True(MachineConfiguration.Protected(security, ancestor: true));
        Assert.False(MachineConfiguration.Protected(security, ancestor: false));
        // The usual permissions of C:\ProgramData. icacls shows the last entry as BUILTIN\Users:(CI)(WD,AD,WEA,WA).
        security.SetSecurityDescriptorSddlForm(
            "O:SYG:SYD:P(A;OICIIO;FA;;;CO)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)(A;CI;0x116;;;BU)");
        Assert.True(MachineConfiguration.Protected(security, ancestor: true));
        Assert.False(MachineConfiguration.Protected(security, ancestor: false));
        foreach (var rights in new[] { "0x2", "0x4", "0x10", "0x100" })
        {
            security.SetSecurityDescriptorSddlForm($"O:SYG:SYD:P(A;;{rights};;;BU)");
            Assert.False(MachineConfiguration.Protected(security, ancestor: false));
        }
        foreach (var rights in new[] { "FA", "GW", "WD", "WO", "SD", "0x40" })
        {
            security.SetSecurityDescriptorSddlForm($"O:SYG:SYD:P(A;;{rights};;;BU)");
            Assert.False(MachineConfiguration.Protected(security, ancestor: true));
        }
    }

    private static MemoryStream Json(string json) => new(Encoding.UTF8.GetBytes(json));
}
