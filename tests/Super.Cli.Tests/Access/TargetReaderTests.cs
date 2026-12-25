using Super.Cli.Access;
using Xunit;

namespace Super.Cli.Tests.Access;

public sealed class TargetReaderTests
{
    private static string[] Read(string kind, params (string Name, string Value)[] values)
    {
        var record = new EventRecord();
        record.Set("security.event", kind);
        foreach (var (name, value) in values)
            record.Set(EventRecord.Resolve(name) ?? EventRecord.Resolve("activity.argument." + name)!, value);
        return TargetReader.Read(record).Select(target => $"{target.Kind}|{target.Name}").ToArray();
    }

    [Theory]
    [InlineData("https://User:Pa55@API.Example.com/v1/secret?token=abc#part", "host|api.example.com")]
    [InlineData("https://api.example.com:443/", "host|api.example.com")]
    [InlineData("http://api.example.com:8080?x=1", "host|api.example.com:8080")]
    [InlineData("https://bücher.example/a", "host|xn--bcher-kva.example")]
    [InlineData("http://[2001:db8::1]:8080/a", "host|[2001:db8::1]:8080")]
    [InlineData("https://10.0.0.5/a", "host|10.0.0.5")]
    // The end of the password looks like a path here.
    [InlineData("https://user:pa/ss@api.example.com/", "http.request|")]
    [InlineData("https://[redacted]/", "http.request|")]
    [InlineData("https://", "http.request|")]
    [InlineData("api/orders", "http.request|")]
    public void OnlyTheHostOfAnAddressIsKept(string url, string expected) => Assert.Equal([expected], Read("http.request", ("RequestUrl", url)));

    [Theory]
    [InlineData(@"\\Files.example.com\Invoices\2026\secret.csv", @"share|\\files.example.com\invoices")]
    [InlineData(@"\\?\UNC\files\invoices\a.csv", @"share|\\files\invoices")]
    [InlineData(@"\\files@SSL@8443\invoices\a.csv", @"share|\\files\invoices")]
    [InlineData("file://files/invoices/a.csv", @"share|\\files\invoices")]
    [InlineData("file://bob:1234@files/invoices/a.csv", @"share|\\files\invoices")]
    [InlineData("file://bob@files/invoices/a.csv", @"share|\\files\invoices")]
    [InlineData("file://bob@contoso:1234@files/invoices/a.csv", @"share|\\files\invoices")]
    // The part before a wrong suffix is no server.
    [InlineData("file://bob:12/34@files/invoices/a.csv", null)]
    [InlineData(@"\\bob:1234@files\invoices\a.csv", null)]
    [InlineData(@"\\files@8443\invoices\a.csv", @"share|\\files\invoices")]
    [InlineData(@"C:\private\a.csv", null)]
    [InlineData(@"\\?\C:\private\a.csv", null)]
    [InlineData("reports/a.csv", null)]
    public void OnlyTheShareOfAPathIsKept(string path, string? expected) =>
        Assert.Equal(expected == null ? [] : [expected], Read("file.write", ("FileName", path)));

    [Theory]
    [InlineData("Server=tcp:SQL01.example.com,1433;Database=Orders;User ID=sa;Password=Pa55", "database|sql01.example.com,1433/Orders")]
    [InlineData(@"Data Source=sql01\prod;Initial Catalog=Orders;pwd=Pa55", @"database|sql01\prod/Orders")]
    [InlineData("Host=pg.example.com;Port=5432;Database=orders;Password=\"a;b\"", "database|pg.example.com/orders")]
    [InlineData("Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=ora.example.com)(PORT=1521))(CONNECT_DATA=(SID=x)));User Id=u;Password=Pa55", "database|ora.example.com")]
    [InlineData("mongodb://user:Pa55@mongo.example.com/orders", "database|mongo.example.com")]
    [InlineData("DSN=Orders;PWD=Pa55", "database|dsn:Orders")]
    [InlineData(@"Provider=ACE;Data Source=C:\private\orders.accdb", "database.execute|")]
    [InlineData(@"Provider=ACE;Data Source=\\files\data\orders.accdb", @"database|\\files\data")]
    [InlineData("Password=Pa55;this is broken", "database.execute|")]
    [InlineData("Server=x y z=Pa55;Database=a", "database.execute|")]
    public void OnlyTheServerAndTheDatabaseOfAConnectionAreKept(string text, string expected)
    {
        string[] targets = Read("database.execute", ("ConnectionString", text));
        Assert.Equal([expected], targets);
        Assert.DoesNotContain("Pa55", string.Concat(targets));
    }

    [Fact]
    public void AssetsQueuesBucketsAndProgramsKeepTheirNames()
    {
        Assert.Equal(["credential|Portal"], Read("credential.read", ("AssetName", "Portal")));
        Assert.Equal(["asset|Limit"], Read("asset.read", ("AssetName", "Limit")));
        Assert.Equal(["secret|ApiKey"], Read("secret.read", ("AssetName", "ApiKey")));
        Assert.Equal(["credential.read|"], Read("credential.read"));
        // The Windows Credential Manager is not Orchestrator.
        Assert.Equal(["credential.read.windows|"], Read("credential.read", ("activity.clr_type", "UiPath.Credentials.Activities.GetCredential")));
        Assert.Equal(["queue|Orders", "bucket|Reports"], Read("business", ("property.QueueName", "Orders"), ("property.StorageBucketName", "Reports")));
        Assert.Equal(["application|report.exe"], Read("process.start", ("FileName", @"C:\Program Files\Tool\report.exe")));
        Assert.Equal(["process.start|"], Read("process.start", ("FileName", "tool.exe /p Pa55")));
        Assert.Equal(["application|SAP Logon"], Read("ui.target", ("Application", "SAP Logon")));
        Assert.Equal(["host|mail.example.com"], Read("mail.send", ("Server", "mail.example.com"), ("Subject", "Hello")));
        Assert.Equal(["mail.send|"], Read("mail.send"));
        Assert.Empty(Read("run.completed"));
        Assert.Empty(Read("business", ("property.Batch", "42")));
        // Totals of a run name no system.
        Assert.Empty(Read("ai.usage"));
        Assert.Empty(Read("ai.budget"));
        Assert.Empty(Read("policy.gap"));
    }

    [Theory]
    [InlineData("SAP Logon", "SAP Logon")]
    [InlineData("Orders - Report (x86)", "Orders - Report (x86)")]
    [InlineData(@"C:\Tools\My Report.exe", "My Report.exe")]
    [InlineData("sqlcmd -U sa -P Hunter2Winter", null)]
    [InlineData("tool --token abc12345XYZ", null)]
    [InlineData("tool /p Hunter2Winter", null)]
    [InlineData("tool.exe Hunter2Winter", null)]
    [InlineData(@"C:\Tools\tool -k Hunter2Winter run.py", null)]
    [InlineData("\"C:\\Tools\\tool.exe\" Hunter2Winter", null)]
    public void ACommandLineIsNoNameOfAProgram(string text, string? expected)
    {
        string[] found = expected == null ? [] : ["application|" + expected];
        Assert.Equal(found, Read("business", ("property.Application", text)));
        Assert.Equal(expected == null ? ["ui.target|"] : found, Read("ui.target", ("Application", text)));
        if (text.Contains('\\')) Assert.Equal(expected == null ? ["process.start|"] : found, Read("process.start", ("FileName", text)));
        Assert.Equal(expected == null || text.Contains('\\') || text.Contains('(') ? ["ai.call|"] : ["ai|" + text], Read("ai.call", ("ai.server", text)));
    }

    [Theory]
    [InlineData("[redacted]")]
    [InlineData("svc-[redacted]")]
    [InlineData("Portal [hmac:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef]")]
    [InlineData("Card 411111******1111")]
    [InlineData("Orders...[truncated, 300 chars]")]
    [InlineData("Configuration details withheld.")]
    public void ANameThatSuperHidIsNoTarget(string text)
    {
        Assert.Equal(["credential.read|"], Read("credential.read", ("AssetName", text)));
        // A rule can give a step that reads an asset another event.
        Assert.Equal(["asset.read|"], Read("http.request", ("AssetName", text)));
        Assert.Empty(Read("business", ("property.QueueName", text), ("property.StorageBucketName", text), ("property.Application", text)));
        Assert.Equal(["ai.call|"], Read("ai.call", ("ai.server", text), ("gen_ai.provider.name", text), ("gen_ai.request.model", text)));
        Assert.Equal(["host|intranet.example.com"], Read("http.request", ("RequestUrl", $"https://orders:{text.Replace(" ", "")}@intranet.example.com/export")));
    }

    [Fact]
    public void AiCallsKeepTheServerAndTheModel()
    {
        Assert.Equal(["ai|ai.example.com", "model|example/demo"], Read("ai.call", ("ai.server", "https://ai.example.com/v1?key=Pa55"),
            ("gen_ai.provider.name", "example"), ("gen_ai.request.model", "demo")));
        Assert.Equal(["ai|orders-mcp"], Read("ai.call", ("ai.server", "orders-mcp")));
        Assert.Equal(["ai|openai"], Read("ai.call", ("gen_ai.provider.name", "openai")));
        Assert.Equal(["ai|ai.example.com"], Read("ai.invoke", ("Endpoint", "https://ai.example.com/")));
        Assert.Equal(["ai.invoke|"], Read("ai.invoke"));
    }

    [Fact]
    public void NamesAreLimitedPrintableAndFreeOfSecrets()
    {
        var text = new SafeText();
        Assert.Equal("Orders?[31m? a", text.Clean("Orders\u001b[31m\u202e a"));
        Assert.Equal("svc.robot@example.com", text.Clean("svc.robot@example.com"));
        Assert.Equal(SafeText.Withheld, text.Clean("AKIA" + "IOSFODNN7EXAMPLE"));
        Assert.Equal(SafeText.Withheld, text.Clean("password=Pa55word-synthetic"));
        Assert.Equal(SafeText.MaxLength + 3, text.Clean(new string('x', 2000)).Length);
        // The answer stays the same after the cache was emptied.
        var small = new SafeText(1);
        Assert.Equal(["a", "b", "a"], new[] { "a", "b", "a" }.Select(small.Clean));
    }
}
