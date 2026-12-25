using System.Activities;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Audit.Activities;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityActivityTests;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>Whole jobs with the settings of an operator. The model of Azure answers behind a proxy for the real host names.</summary>
public sealed class SentinelTests : IDisposable
{
    private static readonly string Http = RunConfiguration.Variable(SuperExtensionsSettingKeys.OutboundHttp);
    private readonly AzureServer _server = new();
    private readonly RobotJob _job = new();
    private readonly List<bool> _results = [];
    private readonly DirectoryInfo _folder = SecurityFileTests.TemporaryFolder();

    public SentinelTests()
    {
        Environment.SetEnvironmentVariable(Http, JsonSerializer.Serialize(new { proxyMode = "explicit", proxyUrl = _server.Address, caBundle = _server.Bundle }));
        RobotJob.Set("SENTINEL_ENDPOINT", "https://" + AzureServer.Host);
        RobotJob.Set("SENTINEL_RULE_ID", AzureServer.Rule);
        Identity(_server.Address + "/msi/token");
    }

    private static void Identity(string? endpoint)
    {
        Environment.SetEnvironmentVariable("IDENTITY_ENDPOINT", endpoint);
        Environment.SetEnvironmentVariable("IDENTITY_HEADER", endpoint == null ? null : AzureServer.IdentityHeader);
    }

    private static void Application(string? secret = AzureServer.Secret)
    {
        RobotJob.Set("SENTINEL_TENANT_ID", AzureServer.Tenant);
        RobotJob.Set("SENTINEL_CLIENT_ID", AzureServer.Client);
        RobotJob.Set("SENTINEL_CLIENT_SECRET", secret);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Http, null);
        Identity(null);
        string all = string.Join('\n', _job.Messages) + string.Join('\n', _job.Records.Select(record => record.GetRawText()));
        _server.Dispose();
        _job.Dispose();
        _folder.Delete(recursive: true);
        foreach (string secret in new[] { AzureServer.Token, AzureServer.Secret, AzureServer.IdentityHeader, "synthetic-detail", "synthetic-password", "secret-value" })
            Assert.DoesNotContain(secret, all);
    }

    private string[] Warnings(string code) => [.. _job.Messages.Where(message => message.Contains(code))];

    private void AssertDelivered()
    {
        Assert.Equal([true], _results);
        Assert.Equal(_job.Records.Select(record => record.Text(Security + "id")), _server.Ids);
        Assert.Empty(Warnings("SUPER-D009"));
        Assert.Empty(Warnings("SUPER-D014"));
    }

    [Fact]
    public void AJobWithAManagedIdentityDeliversTheSameRecordsToSentinelAndToTheFile()
    {
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertDelivered();
        // Each value of the record is in the row, under the name of its column.
        foreach (var (record, row) in _job.Records.Zip(_server.Rows))
        {
            Assert.Equal(record.EnumerateObject().Count(), row.Count);
            foreach (var column in SentinelRow.Columns.Where(column => row.ContainsKey(column.Name)))
                Assert.Equal(record.GetProperty(column.Field).GetRawText(), row[column.Name]!.ToJsonString());
        }
        Assert.All(_server.Posts, post => Assert.Equal(AzureServer.Host, post.Host));
        // Azure answers on the machine itself, so the request for the token uses no proxy.
        Assert.Null(Assert.Single(_server.Tokens).Host);
        Assert.DoesNotContain("client_id", _server.Tokens[0].Path);
    }

    [Fact]
    public void AnAiAuditRecordArrivesWithItsOwnColumns()
    {
        Assert.Null(_job.Run(Job(new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Provider = "example", Model = "model-a", RequireRecord = true })));
        var row = Assert.Single(_server.Rows, row => (string?)row["EventName"] == "ai.call");
        Assert.Equal(("completed", "example", "model-a"), ((string?)row["AiOutcome"], (string?)row["GenAiProviderName"], (string?)row["GenAiRequestModel"]));
    }

    [Theory]
    [InlineData("com", "login.microsoftonline.com")]
    [InlineData("us", "login.microsoftonline.us")]
    [InlineData("cn", "login.partner.microsoftonline.cn")]
    public void TheEndpointSelectsTheSignInAndTheScopeOfItsCloud(string cloud, string login)
    {
        Application();
        string host = "super-abcd.region-1.ingest.monitor.azure." + cloud;
        // The slash at the end comes with some copies of the address.
        RobotJob.Set("SENTINEL_ENDPOINT", $"https://{host}/");
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertDelivered();
        var token = Assert.Single(_server.Tokens);
        Assert.Equal((login, $"https://monitor.azure.{cloud}/.default"), (token.Host, token.Form["scope"]));
        Assert.All(_server.Posts, post => Assert.Equal(host, post.Host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOperatorCanNameAnAssetForTheSecret(bool credentials)
    {
        Application("asset:SentinelSecret");
        var secret = new NetworkCredential("", AzureServer.Secret).SecurePassword;
        var root = Job(Test(_results));
        var values = new Dictionary<string, SecureString> { ["SentinelSecret"] = secret };
        if (credentials) ((SuperInitialize)root.Activities[0]).Credentials = new InArgument<Dictionary<string, SecureString>>(_ => values);
        else _job.Assets["SentinelSecret"] = AzureServer.Secret;
        Assert.Null(_job.Run(root));
        AssertDelivered();
        Assert.Equal(AzureServer.Secret, _server.Tokens[0].Form["client_secret"]);
    }

    [Fact]
    public void ACertificateSignsInWithoutSendingItsKey()
    {
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Sample", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string file = Path.Combine(_folder.FullName, "sample.pfx");
        File.WriteAllBytes(file, certificate.Export(X509ContentType.Pkcs12, "synthetic-password"));
        Application(secret: null);
        RobotJob.Set("SENTINEL_CERTIFICATE_PATH", file);
        RobotJob.Set("SENTINEL_CERTIFICATE_PASSWORD", "synthetic-password");
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertDelivered();
        string[] assertion = _server.Tokens[0].Form["client_assertion"].Split('.');
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(assertion[0] + "." + assertion[1]),
            Convert.FromBase64String(assertion[2].Replace('-', '+').Replace('_', '/').PadRight((assertion[2].Length + 3) / 4 * 4, '=')),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }

    [Fact]
    public void AFederatedTokenComesFromItsFile()
    {
        string file = Path.Combine(_folder.FullName, "token");
        File.WriteAllText(file, "header.synthetic.signature\n");
        Application(secret: null);
        RobotJob.Set("SENTINEL_TOKEN_FILE", file);
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertDelivered();
        Assert.Equal("header.synthetic.signature", _server.Tokens[0].Form["client_assertion"]);
    }

    // The variables of docs/sentinel.md, except the name of the endpoint and the IDs.
    [Fact]
    public void TheVariablesOfTheGuideWork()
    {
        string guide = File.ReadAllText(Path.Combine(Root, "sentinel.md"));
        var variables = Regex.Matches(guide, @"^ *SUPER_SIEM_(\w+)=(\S+)", RegexOptions.Multiline)
            .DistinctBy(match => match.Value).ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);
        Assert.Equal(["SENTINEL_CLIENT_ID", "SENTINEL_CLIENT_SECRET", "SENTINEL_ENDPOINT", "SENTINEL_RULE_ID", "SENTINEL_TENANT_ID"], variables.Keys.Order());
        foreach (var (name, value) in variables) RobotJob.Set(name, value);
        // The model has one rule and one application.
        RobotJob.Set("SENTINEL_RULE_ID", AzureServer.Rule);
        RobotJob.Set("SENTINEL_TENANT_ID", AzureServer.Tenant);
        RobotJob.Set("SENTINEL_CLIENT_ID", AzureServer.Client);
        _job.Assets[variables["SENTINEL_CLIENT_SECRET"]["asset:".Length..]] = AzureServer.Secret;
        Assert.Null(_job.Run(Job(Test(_results))));
        AssertDelivered();
        Assert.Equal(new Uri(variables["SENTINEL_ENDPOINT"]).Host, _server.Posts[0].Host);
    }

    // A project cannot choose where the events go or bring the secret.
    [Fact]
    public void AProjectCanNeitherAddSentinelNorSupplyTheSecret()
    {
        Application(secret: null);
        _job.ProjectSettings["Super.Siem.Sentinel.ClientSecret"] = AzureServer.Secret;
        Assert.Null(_job.Run(Job()));
        Assert.Contains("Set exactly one of", Assert.Single(Warnings("SUPER-D014")));

        RobotJob.Set("SENTINEL_ENDPOINT", null);
        _job.ProjectSettings["Super.Siem.Sentinel.Endpoint"] = "https://" + AzureServer.Host;
        _job.Messages.Clear();
        Assert.Null(_job.Run(Job()));
        Assert.Empty(Warnings("SUPER-D014"));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("ENDPOINT", "not an address", "Endpoint must be")]
    [InlineData("ENDPOINT", "http://super-abcd.westeurope-1.ingest.monitor.azure.com", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://user:secret-value@super-abcd.westeurope-1.ingest.monitor.azure.com", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://super-abcd.westeurope-1.ingest.monitor.azure.com:8443", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://super-abcd.westeurope-1.ingest.monitor.azure.com/dataCollectionRules/secret-value", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://super-abcd.westeurope-1.ingest.monitor.azure.com/?token=secret-value", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://super-abcd.westeurope-1.ingest.monitor.azure.com.secret-value.example", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://ingest.monitor.azure.com", "Endpoint must be")]
    [InlineData("ENDPOINT", "https://super-abcd.westeurope-1.metrics.ingest.monitor.azure.com", "Endpoint must be")]
    [InlineData("RULE_ID", "secret-value", "RuleId must be")]
    [InlineData("RULE_ID", "dcr-x/../secret-value", "RuleId must be")]
    [InlineData("RULE_ID", null, "RuleId must be")]
    [InlineData("STREAM", "Custom-a/secret-value", "Stream must be")]
    [InlineData("STREAM", "Microsoft-Syslog", "Stream must be")]
    [InlineData("TENANT_ID", "secret-value", "Set exactly one of")]
    [InlineData("CLIENT_SECRET", "secret-value", "also needs")]
    [InlineData("CLIENT_SECRET", "asset:Missing", "ClientSecret is not available")]
    [InlineData("TOKEN_FILE", "/run/secret-value", "also needs")]
    [InlineData("MACHINE_STORE", "secret-value", "must be true or false")]
    public void AMistakeInTheSentinelSettingsCostsOnlySentinel(string name, string? value, string reason)
    {
        RobotJob.Set("SENTINEL_" + name, value);
        Assert.Null(_job.Run(Job(Test(_results))));
        // The test reports the missing destination, and the file still has every record.
        Assert.Equal([false], _results);
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        string warning = Warnings("SUPER-D014")[0];
        Assert.Contains("Microsoft Sentinel gets no security events", warning);
        Assert.Contains(reason, warning);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("CLIENT_SECRET")]
    [InlineData("TOKEN_FILE")]
    [InlineData("CERTIFICATE_PATH")]
    [InlineData("CERTIFICATE_THUMBPRINT")]
    public void TwoCredentialsAreNeverMixed(string second)
    {
        Application(secret: second == "CLIENT_SECRET" ? AzureServer.Secret : null);
        RobotJob.Set("SENTINEL_" + second, "secret-value");
        RobotJob.Set(second == "TOKEN_FILE" ? "SENTINEL_CERTIFICATE_PATH" : "SENTINEL_TOKEN_FILE", "secret-value");
        Assert.Null(_job.Run(Job()));
        Assert.Contains("Set exactly one of", Assert.Single(Warnings("SUPER-D014")));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("role", "Monitoring Metrics Publisher")]
    [InlineData("secret", "OAuth invalid_client")]
    [InlineData("file", "Cannot read the file with the federated token")]
    [InlineData("closed", "could not be reached")]
    public void ARefusalOrAMissingServerIsOneMessageAndNeverFailsTheJob(string fault, string reason)
    {
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "3");
        if (fault == "role") _server.RoleActive = false;
        if (fault == "secret") Application("secret-value");
        if (fault == "file")
        {
            Application(secret: null);
            RobotJob.Set("SENTINEL_TOKEN_FILE", Path.Combine(_folder.FullName, "secret-value"));
        }
        if (fault == "closed")
            for (int i = 0; i < 100; i++) _server.Faults.Enqueue("");
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([false], _results);
        Assert.Contains(reason, Assert.Single(_job.Messages, message => message.StartsWith("[SuperExtensions] Microsoft Sentinel ")));
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.Empty(_server.Rows);
    }

    [Fact]
    public void NothingIsSentWhileTheForwarderIsOff()
    {
        RobotJob.Set("ENABLED", "false");
        Assert.Null(_job.Run(Job(Test(_results))));
        Assert.Equal([false], _results);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void CheckSuperConnectionsNamesTheRouteWithoutAToken()
    {
        var status = new Variable<SuperStatus>();
        var root = Job(new CheckSuperConnections { Status = status });
        root.Variables.Add(status);
        SuperStatus? found = null;
        root.Activities.Add(new Probe(status, value => found = value));
        Assert.Null(_job.Run(root));
        Assert.True(Assert.Single(found!.Sinks, sink => sink.Name == SentinelSink.Name).Connectivity!.Reachable);
        var probe = Assert.Single(_server.Requests, request => request.Method != "POST" && !request.IsToken);
        Assert.Equal(AzureServer.Host, probe.Host);
        Assert.False(probe.Headers.ContainsKey("Authorization"));
    }

    private sealed class Probe : CodeActivity, ISuppressArgumentCapture
    {
        private readonly Action<SuperStatus> _read;
        public InArgument<SuperStatus> Value { get; set; }

        internal Probe(Variable<SuperStatus> value, Action<SuperStatus> read)
        {
            _read = read;
            Value = new InArgument<SuperStatus>(value);
        }

        protected override void Execute(CodeActivityContext context) => _read(Value.Get(context));
    }
}
