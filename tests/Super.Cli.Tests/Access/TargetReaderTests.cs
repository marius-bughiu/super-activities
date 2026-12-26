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
    [InlineData("file://bob:12/34@files/invoices/a.csv", "file.write|")]
    [InlineData(@"\\bob:1234@files\invoices\a.csv", "file.write|")]
    [InlineData(@"\\files@8443\invoices\a.csv", @"share|\\files\invoices")]
    [InlineData(@"C:\private\a.csv", null)]
    [InlineData(@"\\?\C:\private\a.csv", null)]
    [InlineData(@"C:\Users\[redacted]\a.csv", null)]
    [InlineData("file:///C:/private/a.csv", null)]
    [InlineData("file:///home/robot/a.csv", null)]
    [InlineData("/home/robot/a.csv", null)]
    [InlineData(@"..\reports\a.csv", null)]
    [InlineData("reports/a.csv", null)]
    // Nobody can tell where these files are.
    [InlineData(@"\\[redacted]\Invoices\report.csv", "file.write|")]
    [InlineData(@"\\?\UNC\[redacted]\invoices\a.csv", "file.write|")]
    [InlineData(@"\\files", "file.write|")]
    [InlineData("//files/invoices/a.csv", "file.write|")]
    [InlineData("file:////files/invoices/a.csv", "file.write|")]
    [InlineData("https://[redacted]/invoices/a.csv", "file.write|")]
    [InlineData("[redacted]", "file.write|")]
    [InlineData(@"[redacted]\a.csv", "file.write|")]
    [InlineData("Configuration details withheld.", "file.write|")]
    [InlineData("files:invoices", "file.write|")]
    [InlineData(" ", "file.write|")]
    public void OnlyTheShareOfAPathIsKept(string path, string? expected) =>
        Assert.Equal(expected == null ? [] : [expected], Read("file.write", ("FileName", path)));

    [Fact]
    public void AFileOperationIsLocalOnlyIfEachOfItsPathsIs()
    {
        const string local = @"C:\data\a.csv", share = @"\\files\invoices\a.csv", hidden = @"\\[redacted]\invoices\a.csv";
        Assert.Equal(["file.write|"], Read("file.write"));
        // Other inputs do not say where the file is.
        Assert.Equal(["file.write|"], Read("file.write", ("Text", local), ("Encoding", "utf-8")));
        Assert.Empty(Read("file.write", ("FileName", local), ("Text", "[redacted]"), ("Encoding", "utf-8")));
        Assert.Equal(["file.write|"], Read("file.write", ("FileName", local), ("Target", hidden)));
        Assert.Equal([@"share|\\files\invoices"], Read("file.write", ("Target", share)));

        Assert.Empty(Read("file.move", ("Path", local), ("Destination", local)));
        Assert.Equal([@"share|\\files\invoices"], Read("file.move", ("Path", local), ("Destination", share)));
        Assert.Equal([@"share|\\files\invoices", "file.move|"], Read("file.move", ("Path", hidden), ("Destination", share)));
        Assert.Equal(["file.move|"], Read("file.move", ("Path", local), ("Destination", hidden)));
        Assert.Equal(["file.move|"], Read("file.move", ("Path", local)));
        // A new name stays in the same folder, and a copy has a source.
        Assert.Empty(Read("file.move", ("activity.clr_type", "UiPath.Core.Activities.RenameFileX"), ("FilePath", local)));
        Assert.Equal(["file.write|"], Read("file.write", ("activity.clr_type", "UiPath.Core.Activities.CopyFile"), ("Path", local)));
        Assert.Empty(Read("file.delete", ("Path", local)));

        // The path has several names.
        Assert.Empty(Read("file.write", ("Target", local)));
        Assert.Equal(["file.write|"], Read("file.write", ("Target", "[redacted]")));
        // A target in another input does not say where the file is.
        Assert.Equal(["host|api.example.com", "file.write|"], Read("file.write", ("Text", "https://api.example.com/")));
        Assert.Equal([@"share|\\files\invoices", "file.write|"], Read("file.write", ("Text", share)));
        Assert.Equal(["host|api.example.com"], Read("file.write", ("Text", "https://api.example.com/"), ("FileName", local)));
        Assert.Equal(["host|api.example.com", "file.move|"], Read("file.move", ("Path", local), ("Text", "https://api.example.com/")));
    }

    [Fact]
    public void AnotherInputDoesNotSayWhereAStepWent()
    {
        (string, string) url = ("Text", "https://api.example.com/");
        Assert.Equal(["host|api.example.com", "process.start|"], Read("process.start", url));
        Assert.Equal(["host|api.example.com", "application|report.exe"], Read("process.start", url, ("FileName", "report.exe")));
        Assert.Equal(["host|api.example.com", "mail.send|"], Read("mail.send", url));
        Assert.Equal(["host|api.example.com", "host|mail.example.com"], Read("mail.send", url, ("Server", "mail.example.com")));
        Assert.Equal([@"share|\\files\data", "database.execute|"], Read("database.execute", ("Sql", @"\\files\data\a.sql")));
        Assert.Equal(["ai|api.example.com"], Read("mcp.invoke", url));
        Assert.Equal([@"share|\\files\data", "mcp.invoke|"], Read("mcp.invoke", ("Text", @"\\files\data\a.txt")));
        // A share that cannot be read stays visible next to a target that can.
        Assert.Equal(["host|api.example.com", "http.request|"], Read("http.request", url, ("Upload", @"\\[redacted]\data\a.csv")));
        Assert.Equal(["host|api.example.com"], Read("http.request", url, ("Upload", @"\\?\C:\data\a.csv")));    }

    [Theory]
    [InlineData("UiPath.Core.Activities.GetRobotCredential", "credential")]
    [InlineData("UiPath.Activities.System.GetUsernamePasswordX", "credential")]
    [InlineData("UiPath.Core.Activities.GetRobotAsset", "asset")]
    [InlineData("UiPath.Core.Activities.GetSecret", "secret")]
    public void TheClassOfAStepSaysWhatItReads(string type, string expected)
    {
        foreach (string kind in new[] { "http.request", "file.write", "asset.read", "credential.read", "secret.read", "mcp.invoke" })
        {
            Assert.Equal([$"{expected}.read|"], Read(kind, ("activity.clr_type", type)));
            Assert.Equal([$"{expected}.read|"], Read(kind, ("activity.clr_type", type), ("AssetName", "[redacted]")));
            Assert.Equal([$"{expected}|Portal"], Read(kind, ("activity.clr_type", type), ("AssetName", "Portal")));
        }
        foreach (string kind in new[] { "business", "activity.fault", "evidence.sealed", "run.completed", "run.faulted" })
            Assert.Empty(Read(kind, ("activity.clr_type", type)));
        Assert.Equal(["ai.call|"], Read("ai.call", ("activity.clr_type", type)));
        Assert.Equal(["credential.read.windows|"], Read("http.request", ("activity.clr_type", "UiPath.Credentials.Activities.GetSecureCredential")));
        Assert.Equal(["http.request|"], Read("http.request", ("activity.clr_type", "UiPath.Core.Activities.GetSecretOther")));
    }

    // The CLI cannot reference the map of the extension, so this finds a new class that reads a credential or an asset.
    [Fact]
    public void EveryClassOfTheDefaultMapThatReadsAnAssetIsKnown()
    {
        using var packages = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "siem-packages.json")));
        var reads = packages.RootElement.EnumerateArray().SelectMany(package => package.GetProperty("types").EnumerateObject())
            .Where(type => type.Value.GetString() is "credential.read" or "asset.read" or "secret.read").DistinctBy(type => type.Name).ToArray();
        Assert.Equal(6, reads.Length);
        foreach (var type in reads)
            Assert.StartsWith(type.Value.GetString()!, Assert.Single(Read("http.request", ("activity.clr_type", type.Name))));
    }

    [Theory]
    [InlineData("Server=tcp:SQL01.example.com,1433;Database=Orders;User ID=sa;Password=Pa55", "database|sql01.example.com,1433/Orders")]
    [InlineData(@"Data Source=sql01\prod;Initial Catalog=Orders;pwd=Pa55", @"database|sql01\prod/Orders")]
    [InlineData("Host=pg.example.com;Port=5432;Database=orders;Password=\"a;b\"", "database|pg.example.com:5432/orders")]
    [InlineData("Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=ora.example.com)(PORT=1521))(CONNECT_DATA=(SID=x)));User Id=u;Password=Pa55", "database|ora.example.com:1521")]
    [InlineData("Server=db.example.com;Port=port;Database=orders", "database|db.example.com/orders")]
    [InlineData("Server=sql01,1433;Port=5000;Database=orders", "database|sql01,1433/orders")]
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

    [Theory]
    [InlineData("Server=sql01;Database=[redacted]")]
    [InlineData("Server=sql01;Initial Catalog=Orders...[truncated, 2048 chars]")]
    public void ADatabaseWithoutAReadableNameLeavesTheTargetOpen(string text) =>
        Assert.Equal(["database|sql01", "database.execute|"], Read("database.execute", ("ConnectionString", text)));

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
        Assert.Equal(expected == null ? ["business|"] : found, Read("business", ("property.Application", text)));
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
        // A rule can give a step that reads an asset another event. Without its class it can be any kind of asset.
        Assert.Equal(["asset.read|", "http.request|"], Read("http.request", ("AssetName", text)));
        Assert.Equal(["business|"], Read("business", ("property.QueueName", text), ("property.StorageBucketName", text), ("property.Application", text)));
        Assert.Equal(["queue|Orders", "business|"], Read("business", ("property.QueueName", "Orders"), ("property.StorageBucketName", text)));
        Assert.Equal(["queue|Orders", "business|"], Read("business", ("property.QueueName", "Orders"), ("property.RequestUrl", text)));
        // A property that names no system hides none.
        Assert.Equal(["queue|Orders"], Read("business", ("property.QueueName", "Orders"), ("property.Customer", text)));
        Assert.Equal(["ai|ai.example.com", "ai.call|"], Read("ai.call", ("ai.server", "ai.example.com"), ("gen_ai.request.model", text)));
        Assert.Equal(["ai.call|"], Read("ai.call", ("ai.server", text), ("gen_ai.provider.name", text), ("gen_ai.request.model", text)));
        Assert.Equal(["host|intranet.example.com"], Read("http.request", ("RequestUrl", $"https://orders:{text.Replace(" ", "")}@intranet.example.com/export")));
    }

    [Fact]
    public void AiCallsKeepTheServerAndTheModel()
    {
        Assert.Equal(["ai|ai.example.com", "model|example/demo"], Read("ai.call", ("ai.server", "https://ai.example.com/v1?key=Pa55"),
            ("gen_ai.provider.name", "example"), ("gen_ai.request.model", "demo")));
        Assert.Equal(["model|demo", "ai.call|"], Read("ai.call", ("gen_ai.request.model", "demo")));
        Assert.Equal(["ai|example", "model|example/demo"], Read("ai.call", ("gen_ai.provider.name", "example"), ("gen_ai.request.model", "demo")));
        Assert.Equal(["ai|ai.example.com", "model|demo"], Read("ai.call", ("ai.server", "ai.example.com"), ("gen_ai.request.model", "demo")));
        Assert.Equal(["ai|orders-mcp"], Read("ai.call", ("ai.server", "orders-mcp")));
        Assert.Equal(["ai|openai"], Read("ai.call", ("gen_ai.provider.name", "openai")));
        Assert.Equal(["ai|ai.example.com"], Read("ai.invoke", ("Endpoint", "https://ai.example.com/")));
        Assert.Equal(["ai.invoke|"], Read("ai.invoke"));
        // The model is known, but not where it runs.
        Assert.Equal(["model|demo", "ai.call|"], Read("ai.call", ("ai.server", "[redacted]"), ("gen_ai.request.model", "demo")));
        Assert.Equal(["host|api.example.com", "http.request|"], Read("http.request", ("RequestUrl", "https://api.example.com/"), ("Callback", "https://[redacted]/")));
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
