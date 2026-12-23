using System.Activities;
using System.Activities.XamlIntegration;
using System.Text;
using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>Runs the files in samples/coordination.</summary>
public sealed class SampleTests
{
    private readonly ManualClock _clock = new();
    private readonly Robot _robot = Robot.Create();
    private readonly Output _output = new();
    private readonly TestServer _server;

    public SampleTests() => _server = new(_clock);

    private Job Run(string name, Dictionary<string, object>? more = null)
    {
        var workflow = ActivityXamlServices.Load(Path.Combine(AppContext.BaseDirectory, "Sample", name + ".xaml"),
            new ActivityXamlServicesSettings { CompileExpressions = true });
        var job = new Job(workflow, _server, _robot.Runtime, inputs: new(more ?? []) { ["in_Connection"] = Make.Secret(Make.Connection) });
        job.App.Extensions.Add<TextWriter>(() => _output);
        return job.Start();
    }

    [Fact]
    public async Task PostInvoicesTakesEachResourceOnlyForItsSteps()
    {
        _output.Written = _ => _output.Holders.Add(_server.Holders);
        var outputs = await Run("PostInvoices").Succeeds();
        Assert.True((bool)outputs["out_Ran"]);
        Assert.Equal(["Scans read", "Ledger updated"], _output.Lines);
        Assert.Equal([
            (ResourceKey.Create("instance", "Invoices"), 1),
            (ResourceKey.Create("semaphore", "ocr/seats"), 2),
            (ResourceKey.Create("lock", "finance/ledger"), 1)
        ], _server.Requests.Select(one => (one.Key, one.Permits)));
        Assert.Equal([2, 2], _output.Holders);
        Assert.Equal(0, _server.Holders);
        Assert.All(_server.Opened, one => Assert.Equal((CoordinationProvider.Redis, Make.Connection), one));
    }

    [Fact]
    public async Task SecondPostInvoicesJobEndsSuccessfullyWithoutWork()
    {
        await _server.Hold("instance", "Invoices");
        var outputs = await Run("PostInvoices").Succeeds();
        Assert.False((bool)outputs["out_Ran"]);
        Assert.Empty(_output.Lines);
        Assert.Contains("skipped its body", Assert.Single(_robot.Lines).Message);
    }

    [Fact]
    public async Task CloseMonthKeepsTheLedgerOfPostInvoices()
    {
        _output.Written = _ => _output.Holders.Add(_server.Holders);
        await Run("CloseMonth").Succeeds();
        Assert.Equal(["Ledger checked", "Month closed"], _output.Lines);
        Assert.Equal(ResourceKey.Create("lock", "finance/ledger"), Assert.Single(_server.Requests).Key);
        Assert.Equal([1, 1], _output.Holders);
        Assert.Equal(0, _server.Holders);
    }

    [Fact]
    public async Task CloseMonthStopsWhenTheLedgerIsNoLongerLocked()
    {
        // The machine sleeps for longer than the lease after the first step.
        _output.Written = _ => _clock.Sleep(60);
        var error = await Run("CloseMonth").Fails<InvalidOperationException>();
        Assert.Equal("The ledger is no longer locked. The month stays open.", error.Message);
        Assert.Equal(["Ledger checked"], _output.Lines);
        // Nothing catches the error here, so the end of the workflow closes the lock instead of Finally.
        await ManualClock.Eventually(() => _server.AllClosed);
    }

    [Fact]
    public async Task RetriedQueueItemRepeatsOnlyTheStepThatFailed()
    {
        Job Process(string item) => Run("PostQueueItem", new() { ["in_Reference"] = item });
        // The mail server is away. Orchestrator retries the item, usually in another job.
        _output.Written = line =>
        {
            if (line.StartsWith("Confirmation", StringComparison.Ordinal)) throw new InvalidOperationException("No mail server.");
        };
        await Process("INV-4711").Fails<InvalidOperationException>();
        Assert.Equal("Invoice posted", _output.Lines[0]);
        _output.Lines.Clear();
        _output.Written = _ => { };

        var document = (string)(await Process("INV-4711").Succeeds())["out_Document"];
        Assert.Matches("^DOC-[0-9a-f]{8}$", document);
        // The invoice was posted by the first job, and its number is still known.
        Assert.Equal([$"Confirmation sent for {document}"], _output.Lines);
        Assert.Contains("Post the invoice once skipped its body", Assert.Single(_robot.Lines).Message);

        // A third run does nothing, and another item starts from the beginning.
        Assert.Equal(document, (await Process("INV-4711").Succeeds())["out_Document"]);
        Assert.Single(_output.Lines);
        Assert.NotEqual(document, (await Process("INV-4712").Succeeds())["out_Document"]);
        Assert.Equal(3, _output.Lines.Count);

        // Items without a reference would share their steps. The guide promises an error instead.
        Assert.Contains("needs a queue item", (await Process("").Fails<ArgumentException>()).Message);
        Assert.Equal(3, _output.Lines.Count);
    }

    /// <summary>Receives the text of the Write Line steps.</summary>
    private sealed class Output : StringWriter
    {
        internal Action<string> Written { get; set; } = _ => { };
        internal List<string> Lines { get; } = [];
        internal List<int> Holders { get; } = [];
        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            Lines.Add(value!);
            Written(value!);
        }
    }
}
