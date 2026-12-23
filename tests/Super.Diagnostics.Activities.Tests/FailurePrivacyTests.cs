using System.Activities;
using System.Activities.Statements;
using System.Collections;
using System.Net;
using System.Text.Json;
using Super.Extensions;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FailurePrivacyTests : IDisposable
{
    private const string Hidden = "withheld-canary";
    private const string Prefix = FailureSettings.Prefix;
    private readonly DirectoryInfo _folder = FlightFilesTests.TemporaryFolder();

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void CatchIncludesApprovedValuesAndOnlyTheScreenshotName()
    {
        var exception = new InvalidOperationException("Invoice rejected")
        {
            Source = "/private/" + Hidden + "/library.dll",
            HelpLink = "file:///private/" + Hidden + "/manual"
        };
        var payload = new UntrustedError();
        exception.Data[Hidden] = payload;
        exception.Data["local"] = _folder.FullName;
        var account = new NetworkCredential(Hidden, Hidden);
        using var pin = account.SecurePassword;
        var variables = new Dictionary<string, object>
        {
            ["Region"] = "West", ["region"] = Hidden, ["Unlisted"] = Hidden,
            ["UserPassword"] = Hidden, ["Login"] = account, ["Pin"] = pin
        };
        var settings = Settings("Region, UserPassword, Login, Pin", screenshot: true);
        var snapshot = Read(Invoke(settings, exception, variables, "invoice_4-B.PNG", caught: true));

        Assert.Equal("available", snapshot.GetProperty("sourceStatus"u8).GetString());
        Assert.Equal(0, payload.Reads);
        Assert.DoesNotContain("NetworkCredential", snapshot.GetRawText());
        Assert.DoesNotContain("SecureString", snapshot.GetRawText());
        var cause = Assert.Single(snapshot.GetProperty("exceptions"u8).EnumerateArray());
        Assert.Equal("Invoice rejected", cause.GetProperty("message"u8).GetString());
        Assert.All(cause.GetProperty("stack"u8).EnumerateArray(), frame =>
        {
            Assert.DoesNotContain("/", frame.GetString());
            Assert.DoesNotContain(@"\", frame.GetString());
        });
        var region = Assert.Single(snapshot.GetProperty("variables"u8).EnumerateObject());
        Assert.Equal("Region", region.Name);
        Assert.Equal("West", region.Value.GetString());
        Assert.Equal("invoice_4-B.PNG", snapshot.GetProperty("screenshotReference"u8).GetString());
    }

    [Fact]
    public void ManualSaveDoesNotInspectAnUntrackedExceptionOrImplicitlyOptInToExtraData()
    {
        var exception = new UntrustedError();
        var snapshot = Read(Invoke(Settings(), exception, new() { ["Region"] = Hidden }, Hidden + ".jpg"));

        Assert.Equal(0, exception.Reads);
        Assert.Equal("unavailable", snapshot.GetProperty("sourceStatus"u8).GetString());
        Assert.Empty(snapshot.GetProperty("exceptions"u8).EnumerateArray());
        Assert.Empty(snapshot.GetProperty("variables"u8).EnumerateObject());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("screenshotReference"u8).ValueKind);
    }

    [Theory]
    [InlineData("Name", "Password", false)]
    [InlineData("KEY", "SessionToken", false)]
    [InlineData("Name", "Region", true)]
    public void UnlistedLabelsStillControlWhetherValueCanBeSaved(string label, string name, bool visible)
    {
        var variables = new Dictionary<string, object> { ["Value"] = visible ? "West" : Hidden, [label] = name };
        var snapshot = Read(Invoke(Settings("Value"), new Exception(), variables));
        var kept = snapshot.GetProperty("variables"u8);
        if (visible) Assert.Equal("West", Assert.Single(kept.EnumerateObject()).Value.GetString());
        else Assert.Empty(kept.EnumerateObject());
    }

    [Fact]
    public void OversizeDictionaryCannotHideATrailingSensitiveLabel()
    {
        var variables = new Dictionary<string, object> { ["Value"] = Hidden, ["Region"] = "West" };
        for (int i = 0; i < 254; i++) variables.Add("Field" + i, i);
        variables.Add("Name", "Password");
        var snapshot = Read(Invoke(Settings("Value,Region"), new Exception(), variables));
        Assert.True(snapshot.GetProperty("truncated"u8).GetBoolean());
        Assert.Empty(snapshot.GetProperty("variables"u8).EnumerateObject());
    }

    [Theory]
    [InlineData("../withheld-canary.png")]
    [InlineData(@"C:\private\withheld-canary.jpg")]
    [InlineData("withheld-canary.gif")]
    [InlineData("withheld-canary.png.jpg")]
    [InlineData("ORDER-123456.jpg")]
    public void UnsafeScreenshotNamesAndPolicyExcludedValuesAreOmitted(string image)
    {
        const string policy = """{"mode":"drop","properties":["Region","Order"],"patterns":["ORDER-[0-9]{6}"]}""";
        var variables = new Dictionary<string, object> { ["Region"] = "West", ["Order"] = "ORDER-123456", ["Other"] = Hidden };
        var snapshot = Read(Invoke(Settings("Region,Order,Other", screenshot: true), new Exception(),
            variables, image, policy: policy));
        Assert.DoesNotContain("ORDER-123456", snapshot.GetRawText());
        Assert.Equal("Region", Assert.Single(snapshot.GetProperty("variables"u8).EnumerateObject()).Name);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("screenshotReference"u8).ValueKind);
    }

    [Fact]
    public void OperatorCanWithholdMessagesAndStacksThroughoutTheExceptionChain()
    {
        var error = new InvalidOperationException(Hidden, new ArgumentException(Hidden));
        var snapshot = Read(Invoke(Settings("Error", details: false, capture: true), error,
            new() { ["Error"] = error }, caught: true));
        Assert.Empty(snapshot.GetProperty("variables"u8).EnumerateObject());
        var errors = snapshot.GetProperty("exceptions"u8);
        Assert.Equal(2, errors.GetArrayLength());
        Assert.All(errors.EnumerateArray(), item =>
        {
            Assert.Equal(JsonValueKind.Null, item.GetProperty("message"u8).ValueKind);
            Assert.Empty(item.GetProperty("stack"u8).EnumerateArray());
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkflowCannotEnableSnapshotWritesWithoutAnOperatorPolicy(bool workflowRequests)
    {
        var inputs = new Dictionary<string, string> { [RecorderSettings.Prefix + "Enabled"] = "true" };
        if (workflowRequests)
        {
            inputs[Prefix + "Enabled"] = "true";
            inputs[Prefix + "Directory"] = _folder.FullName;
        }
        var settings = RecorderSettings.Read(new RunConfiguration(inputs: inputs));
        Assert.True(settings.Enabled);
        Assert.Null(settings.Failures);
        Assert.Equal(new Receipt(false, "", ""), Invoke(settings, new InvalidOperationException(Hidden), caught: true));
        Assert.Empty(_folder.GetFileSystemInfos());
    }

    private RecorderSettings Settings(string? names = null, bool screenshot = false, bool details = true, bool capture = true)
    {
        var machine = new Dictionary<string, string>
        {
            [Prefix + "Enabled"] = "true", [Prefix + "Directory"] = _folder.FullName,
            [RecorderSettings.Prefix + "CaptureArguments"] = capture.ToString()
        };
        if (names != null) machine[Prefix + "VariableNames"] = names;
        if (screenshot) machine[Prefix + "IncludeScreenshotReference"] = "true";
        if (!details) machine[Prefix + "IncludeMessages"] = machine[Prefix + "IncludeStack"] = "false";
        return RecorderSettings.Read(new RunConfiguration(machine: () => machine));
    }

    private JsonElement Read(Receipt receipt)
    {
        Assert.True(receipt.Saved);
        Assert.Equal(Assert.Single(_folder.GetFiles()).FullName, receipt.FilePath);
        Assert.Equal(File.ReadAllText(receipt.FilePath), receipt.Json);
        Assert.DoesNotContain(_folder.Name, receipt.Json);
        Assert.DoesNotContain(Hidden, receipt.Json);
        return JsonSerializer.Deserialize<JsonElement>(receipt.Json);
    }

    private sealed record Receipt(bool Saved, string FilePath, string Json);

    private static Receipt Invoke(RecorderSettings settings, Exception error, Dictionary<string, object>? variables = null,
        string? image = null, bool caught = false, string? policy = null)
    {
        var exception = new DelegateInArgument<Exception>("caught");
        var saved = new Variable<bool>();
        var path = new Variable<string>();
        var json = new Variable<string>();
        var results = new List<Receipt>();
        var save = new SaveFailureSnapshot
        {
            Failure = caught ? new InArgument<Exception>(c => exception.Get(c)) : new InArgument<Exception>(_ => error),
            Saved = saved, FilePath = path, Json = json
        };
        if (variables != null) save.Variables = new InArgument<Dictionary<string, object>>(_ => variables);
        if (image != null) save.ScreenshotReference = image;
        var root = new Sequence
        {
            Variables = { saved, path, json },
            Activities =
            {
                caught ? new TryCatch
                {
                    Try = new Throw { Exception = new InArgument<Exception>(_ => error) },
                    Catches = { new Catch<Exception> { Action = new ActivityAction<Exception>
                        { Argument = exception, Handler = save } } }
                } : save,
                new AddToCollection<Receipt>
                {
                    Collection = new InArgument<ICollection<Receipt>>(_ => results),
                    Item = new InArgument<Receipt>(c => new Receipt(saved.Get(c), path.Get(c), json.Get(c)))
                }
            }
        };
        var inputs = new Dictionary<string, string> { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true" };
        if (policy != null) inputs[SuperExtensionsSettingKeys.RedactionPolicy] = policy;
        new WorkflowInvoker(root).UseSuperExtensions(root, [new FlightRecorderExtension(settings)], captureArguments: true,
            projectSettings: new RunConfiguration(inputs: inputs)).Invoke(TimeSpan.FromSeconds(15));
        return Assert.Single(results);
    }

    private sealed class UntrustedError : Exception
    {
        internal int Reads { get; private set; }
        public override string Message { get { Reads++; return Hidden; } }
        public override string? StackTrace { get { Reads++; return Hidden; } }
        public override IDictionary Data { get { Reads++; return base.Data; } }
    }
}
