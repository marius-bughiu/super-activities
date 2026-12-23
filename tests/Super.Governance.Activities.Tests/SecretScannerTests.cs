using System.Text;
using Super.Extensions;
using Super.Shared;
using Xunit;

namespace Super.Governance.Activities.Tests;

#pragma warning disable SUPEREXP001
public sealed class SecretScannerTests
{
    private static readonly SecretScanner Scanner = new();
    private static readonly string Password = Synthetic.Get("password"), Random = Synthetic.Get("random");

    public static TheoryData<int> Formats() => new(Enumerable.Range(0, Synthetic.Formats.Length));

    [Theory]
    [MemberData(nameof(Formats))]
    public void RecognizesEachFormatThatRuntimeRedactionMasks(int index)
    {
        var (kind, text, secret) = Synthetic.Formats[index];
        Assert.Equal([kind], Scanner.Find(text));

        // The rules and the running workflow share one list of formats.
        string masked = text;
        foreach (var match in RedactionDetectors.Default.Find(text).Reverse())
            masked = masked.Remove(match.Index, match.Length).Insert(match.Index, "[masked]");
        Assert.DoesNotContain(secret, masked);
    }

    [Fact]
    public void EveryFormatHasAnExample() => Assert.Equal(
        SecretFormats.All.Select(format => format.Kind).Distinct().Order(), Synthetic.Formats.Select(format => format.Kind).Distinct().Order());

    // Redaction checks every name and value of an event, so ordinary text must not reach a pattern.
    [Theory]
    [InlineData("Executing")]
    [InlineData("Log Message")]
    [InlineData("Order 17: posted (2 of 3)")]
    public void OrdinaryTextHasNoneOfTheCharactersThatFormatsNeed(string text) =>
        Assert.DoesNotContain(SecretFormats.All, format => text.Contains(format.Mark));

    // Each pair is a name and a value that only looks like a credential.
    public static TheoryData<string?, string> Harmless() => new()
    {
        { null, "AKIA" + "IOSFODNN7EXAMPLE" },
        { null, $"AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNO{Synthetic.Text(74)}==" },
        { null, "https://hooks.slack.com/" + "services/T00000000/B00000000/XXXXXXXXXXXXXXXXXXXXXXXX" },
        { null, "pk_live_" + Synthetic.Text(24) },
        { null, "ghp_" + new string('x', 36) },
        { null, "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789" },
        { null, $"-----BEGIN PUBLIC KEY-----\n{Synthetic.Text(64)}\n-----END PUBLIC KEY-----" },
        { null, $"-----BEGIN CERTIFICATE-----\n{Synthetic.Text(64)}\n-----END CERTIFICATE-----" },
        { null, "key.Replace(\"-----BEGIN PRIVATE KEY-----\", \"\")" },
        { null, "eyes.open.now" },
        { null, "Bearer {0}" },
        { null, "Bearer <token>" },
        { null, "Bearer ${TOKEN}" },
        { null, "Authorization: Basic dXNlcjo=" },
        { null, "Basic authentication" },
        { null, "https://user:password@contoso.com" },
        { null, "https://user:{0}@contoso.com" },
        { null, "https://[::1]:8080/@orders" },
        { null, "https://contoso.com:8080?sender=orders@contoso.com" },
        { null, "Server=db;User Id=orders;Password=***" },
        { null, "Server=db;User Id=orders;Password={0}" },
        { null, "Driver={SQL Server};Server=db;Pwd={0}" },
        { null, "Driver={SQL Server};Server=db;Pwd={password}" },
        { null, "Driver={SQL Server};Server={server};Pwd={login}" },
        { null, "Driver={SQL Server};Server=db;Pwd={db_password1}" },
        { null, "Driver={SQL Server};Server=db;Pwd={${PASSWORD}}" },
        { null, "Driver={SQL Server};Server=db;Pwd={{{0}}}" },
        { null, "Server=db;User Id=orders;Password={value-1}" },
        { null, "Server=db;User Id=orders;Password=" },
        { null, "The password = the name of the asset" },
        { null, "if (user == null || password == null) return;" },
        { null, "user == name && pwd==null" },
        { null, "if (user==login && password==expected) return;" },
        { null, "user==login; Assert.True(password==form.Password);" },
        { null, "server==name ? 1 : pwd==args[0] ? 2 : 3" },
        { null, Synthetic.Text(40) },
        { "password", "" },
        { "password", "   " },
        { "password", "abc" },
        { "password", "********" },
        { "password", "<your password>" },
        { "password", "%PASSWORD%" },
        { "password", "$(DbPassword)" },
        { "password", "{{ password }}" },
        { "password", "changeme" },
        { "password", "asset:OrderSystem" },
        { "password", "@Microsoft.KeyVault(SecretUri=https://orders.vault.azure.net/secrets/db)" },
        { "password", "OrderSystemPassword" },
        { "password", "Get Credential" },
        { "password", "6f9619ff-8b86-d011-b42d-00c04fc964ff" },
        { "apiToken", "OrderServiceV2" },
        { "apiToken", "https://contoso.com/oauth2/v2.0/issue" },
        { "apiToken", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789" },
        { "apiToken", "aaaaaaaaaaaaaaaaaaaaaaab1" },
        { "nextPageToken", Synthetic.Text(40) },
        { "CancellationToken", Synthetic.Text(40) },
        { "TokenUrl", Synthetic.Text(40) },
        { "PasswordHash", Synthetic.Text(40) },
        { "SecretName", "Tulip" },
        { "CredentialType", "Generic" },
        { "ForcePasswordChangeNextLogin", "True1" },
        { "key", Synthetic.Text(40) },
    };

    [Theory]
    [MemberData(nameof(Harmless))]
    public void IgnoresPlaceholdersReferencesAndIdentifiers(string? name, string value) =>
        Assert.Empty(Scanner.Find(value, name));

    [Theory]
    [InlineData("password", "password")]
    [InlineData("in_DatabasePwd2", "password")]
    [InlineData("SMTP pass-phrase", "password")]
    [InlineData("clientSecret", "secret")]
    [InlineData("client_secret_value", "secret")]
    public void ReportsAnOrdinaryWordInAPassword(string name, string kind) => Assert.Equal([kind], Scanner.Find(Password, name));

    [Theory]
    [InlineData("apiToken", "token")]
    [InlineData("in_ApiKey", "key")]
    [InlineData("Ocp-Apim-Subscription-Key", "key")]
    [InlineData("OAuth2Token", "token")]
    public void ReportsRandomTextInATokenOrKey(string name, string kind)
    {
        Assert.Equal([kind], Scanner.Find(Random, name));
        Assert.Empty(Scanner.Find("OrderExportService", name));
    }

    // ODBC writes a value with special characters in braces and doubles a closing brace inside it.
    [Theory]
    [InlineData("Driver=ODBC;Server=db;Pwd={@}")]
    [InlineData("DSN=orders;PWD = {@} ; Encrypt=yes")]
    [InlineData("FileDsn=orders.dsn;Uid=orders;Pwd={x;&}}@}")]
    [InlineData("driver=;pwd={@")]
    public void ReadsAnOdbcPasswordInBraces(string text)
    {
        Assert.Equal(["connection string password"], Scanner.Find(text.Replace("@", Password)));
        // Every brace could start a value, and none of them ends.
        Assert.Single(Scanner.Find(string.Concat(Enumerable.Repeat("driver=;pwd={", 20_000))));
    }

    // A template or an empty value can stand in front of the real password.
    [Theory]
    [InlineData("Server=db;Password={0};Pwd=@;Encrypt=true", 1)]
    [InlineData("Password=***;Server=db;Password=;Password=@", 1)]
    [InlineData("Server=a;Password={0}\nServer=b;Password=@", 1)]
    [InlineData("Server=db;Password={0};Pwd={1};Encrypt=true", 0)]
    [InlineData("Password={0};Pwd=@", 0)] // No second keyword.
    public void ChecksEveryPasswordOfAConnectionString(string text, int count) =>
        Assert.Equal(count, Scanner.Find(text.Replace("@", Password)).Count(kind => kind == "connection string password"));

    [Theory]
    [InlineData("server=a;pwd={0}")]
    [InlineData("server=a;pwd={{0")]
    [InlineData("server=a;pwd={{0;")]
    [InlineData("server=a;pwd={***}}")]
    [InlineData("server=a;pwd=\"***")]
    [InlineData("server=a;pwd='***;")]
    [InlineData("server=a;pwd=***;")]
    [InlineData("server=a;pwd= ")]
    public void ManyPlaceholdersTakeLittleTime(string part)
    {
        string text = string.Concat(Enumerable.Repeat(part, SecretScanner.MaxText / part.Length));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Scanner.Find(text);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ReadsPairsAndHeadersInsideText()
    {
        string basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("orders:" + Password));
        Assert.Equal(["token"], Scanner.Find("Authorization: Bearer " + Random));
        Assert.Equal(["password"], Scanner.Find("Basic " + basic));
        Assert.Equal(["secret"], Scanner.Find($$"""{ "client_secret": "{{Password}}" }"""));
        Assert.Equal(["secret"], Scanner.Find($"grant_type=client_credentials&client_secret={Password}&scope=OR.Assets"));
        Assert.Equal(["password"], Scanner.Find($"<soap><Password>{Password}</Password></soap>"));
        Assert.Equal(["password"], Scanner.Find($"$password = '{Password}'"));
    }

    [Fact]
    public void ThresholdAndNamesComeFromTheRule()
    {
        Assert.Empty(new SecretScanner(entropy: 6).Find(Random, "apiToken"));
        // Hexadecimal text has at most four bits per character, so its threshold is lower.
        string hex = Synthetic.Text(40, "0123456789abcdef");
        Assert.Equal(["token"], Scanner.Find(hex, "apiToken"));
        Assert.Empty(new SecretScanner(entropy: 4.5).Find(hex, "apiToken"));

        var german = new SecretScanner(["Kennwort", "no"]);
        Assert.Equal(["password"], german.Find(Password, "in_Kennwort"));
        Assert.Empty(german.Find(Password, "password"));
        Assert.False(german.IsCredentialName("casino"));
    }

    [Fact]
    public void ReportsEveryKindOnce()
    {
        string github = Synthetic.Get("github");
        Assert.Equal(["AWS access key ID", "GitHub token"], Scanner.Find($"{github} {Synthetic.Get("aws")} {github}"));
    }

    // One second is the limit of a single pattern. Text without a match must stay far below it.
    [Theory]
    [InlineData("password=")]
    [InlineData("<a>")]
    [InlineData("eyJ.")]
    [InlineData("a ")]
    [InlineData("\"a\":")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    [InlineData("://a:")]
    [InlineData("Bearer ")]
    public void RepeatedTextDoesNotStallTheScan(string unit)
    {
        string text = string.Concat(Enumerable.Repeat(unit, 2 * SecretScanner.MaxText / unit.Length));
        Assert.Empty(Scanner.Find(text));
    }
}
