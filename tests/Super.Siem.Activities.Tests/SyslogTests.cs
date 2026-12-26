using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityActivityTests;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>Whole jobs with the settings of an operator.</summary>
public sealed class SyslogTests : IDisposable
{
    private static readonly string Http = RunConfiguration.Variable(SuperExtensionsSettingKeys.OutboundHttp);
    private readonly SyslogServer _server = new();
    private readonly RobotJob _job = new();
    private readonly List<bool> _results = [];

    public SyslogTests()
    {
        // Syslog ignores the proxy of these settings and uses their certificates.
        Environment.SetEnvironmentVariable(Http, JsonSerializer.Serialize(new { proxyMode = "explicit", proxyUrl = "http://127.0.0.1:1", caBundle = _server.Bundle }));
        RobotJob.Set("SYSLOG_ADDRESS", _server.Address);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Http, null);
        Assert.All(_job.Messages, message => Assert.DoesNotContain("secret-value", message));
        _server.Dispose();
        _job.Dispose();
    }

    private string[] Warnings(string code) => [.. _job.Messages.Where(message => message.Contains(code))];

    [Fact]
    public void AJobDeliversTheSameRecordsToSyslogAndToTheFile()
    {
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([true], _results);
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.Equal(_job.Records.Select(record => record.GetRawText()), _server.Messages().Select(message => Produced(message.Split(" - ", 2)[1]).GetRawText()));
        Assert.Empty(Warnings("SUPER-D009"));
        Assert.Empty(Warnings("SUPER-D014"));
    }

    [Theory]
    [InlineData("cef", "CEF:0|Super|Super Activities|", "externalId=")]
    [InlineData("leef", "LEEF:2.0|Super|Super Activities|", "EventId=")]
    public void TheOperatorChoosesTheFormatAndTheFraming(string format, string start, string id)
    {
        RobotJob.Set("SYSLOG_FORMAT", format);
        RobotJob.Set("SYSLOG_FRAMING", "newline");
        RobotJob.Set("SYSLOG_FACILITY", "13");
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([true], _results);
        var messages = _server.Messages(counted: false);
        Assert.All(messages, message => Assert.Contains(" - " + start, message));
        Assert.All(messages, message => Assert.StartsWith("<110>1 ", message));
        Assert.Equal(_job.Records.Select(record => record.Text(Security + "id")), messages.Select(message => Regex.Match(message, id + "([0-9a-f-]{36})").Groups[1].Value));
    }

    [Fact]
    public void PlainTcpNeedsItsOwnAddress()
    {
        using var plain = new SyslogServer(tls: false);
        RobotJob.Set("SYSLOG_ADDRESS", plain.Address);
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([true], _results);
        Assert.Equal(3, plain.Messages().Length);
        Assert.Equal(0, _server.Connections);
    }

    // The variables of docs/syslog.md, except the name of the receiver.
    [Fact]
    public void TheVariablesOfTheGuideWork()
    {
        string guide = File.ReadAllText(Path.Combine(Root, "syslog.md"));
        var variables = Regex.Matches(guide, @"^ *SUPER_SIEM_(\w+)=(\S+)", RegexOptions.Multiline).Select(match => (Name: match.Groups[1].Value, Value: match.Groups[2].Value)).ToArray();
        Assert.Equal(["SYSLOG_ADDRESS", "SYSLOG_FORMAT", "SYSLOG_FRAMING"], variables.Select(variable => variable.Name).Distinct().Order());
        foreach (var (name, value) in variables) RobotJob.Set(name, value);
        RobotJob.Set("SYSLOG_ADDRESS", _server.Address);
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([true], _results);
        Assert.All(variables.Where(variable => variable.Name == "SYSLOG_ADDRESS"), variable =>
            Assert.True(SyslogSettings.Read(new RunConfiguration(environment: _ => null, machine: () => new Dictionary<string, string>()), variable.Value, out bool encrypted).Port > 0 && encrypted));
    }

    // Studio and the operator look up a field in these tables.
    [Theory]
    [InlineData("Cef")]
    [InlineData("Leef")]
    public void TheMappingTablesOfTheGuideAreComplete(string format)
    {
        string guide = File.ReadAllText(Path.Combine(Root, "syslog.md")).ReplaceLineEndings("\n");
        string section = guide[guide.IndexOf($"### {format.ToUpperInvariant()}", StringComparison.Ordinal)..];
        var listed = Regex.Matches(section[..section.IndexOf("\n## ", 5, StringComparison.Ordinal)].Split("\n### ")[0], @"^\| `(\w+)` \| `(\w+)`", RegexOptions.Multiline)
            .Select(row => (row.Groups[1].Value, row.Groups[2].Value));
        Assert.Equal(SyslogEncoder.Mapping(Enum.Parse<SyslogFormat>(format)), listed);
    }

    [Fact]
    public void AProjectCannotChooseTheReceiver()
    {
        RobotJob.Set("SYSLOG_ADDRESS", null);
        _job.ProjectSettings["Super.Siem.Syslog.Address"] = _server.Address;
        Assert.Null(_job.Run(Job()));
        Assert.Empty(Warnings("SUPER-D014"));
        Assert.Equal(0, _server.Connections);
    }

    [Theory]
    [InlineData("ADDRESS", "secret-value", "Address must")]
    [InlineData("ADDRESS", "https://secret-value.example", "Address must")]
    [InlineData("ADDRESS", "udp://secret-value.example:514", "Address must")]
    [InlineData("ADDRESS", "tls://user:secret-value@siem.example.com", "Address must")]
    [InlineData("ADDRESS", "tls://siem.example.com/secret-value", "Address must")]
    [InlineData("ADDRESS", "tls://siem.example.com?secret-value", "Address must")]
    [InlineData("ADDRESS", "tls://siem.example.com:0", "Address must")]
    [InlineData("ADDRESS", "tls:///", "Address must")]
    [InlineData("ADDRESS", "tcp://siem.example.com", "needs a port")]
    [InlineData("FORMAT", "secret-value", "Format must")]
    [InlineData("FRAMING", "secret-value", "Framing must")]
    [InlineData("FACILITY", "24", "Facility must be a number from 0 to 23")]
    [InlineData("MAX_BYTES", "4095", "MaxBytes must be a number from 4096 to 65536")]
    [InlineData("MAX_BYTES", "65537", "MaxBytes must")]
    public void AMistakeInTheSyslogSettingsCostsOnlySyslog(string name, string value, string reason)
    {
        RobotJob.Set("SYSLOG_" + name, value);
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertOff(reason);
    }

    [Fact]
    public void AMistakeInTheNetworkSettingsNeverMeansLessSecurity()
    {
        Environment.SetEnvironmentVariable(Http, """{"caBundle":"/secret-value/missing.pem"}""");
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertOff("Check the outbound HTTP settings");
    }

    private void AssertOff(string reason)
    {
        Assert.Equal([false], _results);
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        string warning = Warnings("SUPER-D014")[0];
        Assert.Contains("The syslog receiver gets no security events in this run.", warning);
        Assert.Contains(reason, warning);
        Assert.Equal(0, _server.Connections);
    }

    [Theory]
    [InlineData("tls://siem.example.com", "siem.example.com", 6514)]
    [InlineData("TLS://192.0.2.1:10514/", "192.0.2.1", 10514)]
    [InlineData("tcp://[2001:db8::1]:514", "2001:db8::1", 514)]
    public void AnAddressNamesTheHostAndThePort(string address, string host, int port)
    {
        var settings = SyslogSettings.Read(new RunConfiguration(environment: _ => null, machine: () => new Dictionary<string, string>()), address, out bool encrypted);
        Assert.Equal((host, port, !address.StartsWith("tcp")), (settings.Host, settings.Port, encrypted));
    }

    // The operating system can still offer TLS 1.0 and 1.1.
    [Theory]
    [InlineData("{}", SslProtocols.Tls12 | SslProtocols.Tls13)]
    [InlineData("""{"minimumTls":"1.3"}""", SslProtocols.Tls13)]
    public void AnOldTlsVersionIsNeverOffered(string http, SslProtocols expected)
    {
        var options = SyslogSettings.Secure(OutboundHttp.FromSettings(HttpProfileSettings.Read(new RunConfiguration(environment: name => name == Http ? http : null,
            machine: () => new Dictionary<string, string>()), environmentPassword: true)).CreateTlsOptions("siem.example.com"));
        Assert.Equal((expected, "siem.example.com"), (options.EnabledSslProtocols, options.TargetHost));
        // Without a private authority the normal checks of the system apply.
        Assert.Null(options.RemoteCertificateValidationCallback);
    }

    [Fact]
    public void ABrokenReceiverIsReportedAndNeverFailsTheJob()
    {
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "3");
        for (int i = 0; i < 100; i++) _server.Faults.Enqueue(SyslogFault.Reset);
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([false], _results);
        Assert.Contains(_job.Messages, message => message.StartsWith("[SuperExtensions] The syslog receiver ") && message.Contains("Super repeats the messages"));
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.Empty(_server.Received);
    }

    [Fact]
    public void NothingIsSentWhileTheForwarderIsOff()
    {
        RobotJob.Set("ENABLED", "false");
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([false], _results);
        Assert.Equal(0, _server.Connections);
    }
}
