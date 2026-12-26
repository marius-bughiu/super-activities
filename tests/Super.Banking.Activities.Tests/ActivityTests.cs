using System.Activities;
using System.Data;
using System.Text;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class ActivityTests : Folder
{
    private static InArgument<T> In<T>(T value) => new(_ => value);

    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Sample", name);

    // The two samples describe the same account and day. Everything that both formats carry must be equal.
    [Fact]
    public void TheSameStatementInTwoFormatsGivesTheSameTransactions()
    {
        var camt = WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = Sample("statement.xml") });
        var mt940 = WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = Sample("statement.sta") });
        Assert.Equal(("camt.053.001.08", "MT940"), ((string)camt["Format"], (string)mt940["Format"]));
        string[] shared = ["Statement", "Transaction", "Account", "BookingDate", "ValueDate", "Amount", "Currency", "Status", "IsReversal", "CustomerReference", "BankReference"];
        static object?[][] All(object table, string[] columns) => [.. Enumerable.Range(0, ((DataTable)table).Rows.Count).Select(row => ((DataTable)table).Values(row, columns))];
        var transactions = All(camt["Transactions"], shared);
        Assert.Equal(4, transactions.Length);
        Assert.Equal(transactions, All(mt940["Transactions"], shared));
        Assert.Equal([1, 3, Iban, new DateTime(2026, 3, 3), new DateTime(2026, 3, 2), 20.00m, "EUR", "Booked", true, "PAY-09", "B0003"], transactions[2]);
        string[] statement = ["Account", "Currency", "OpeningBalance", "ClosingBalance", "TransactionCount", "BookedCredits", "BookedDebits"];
        Assert.Equal(All(camt["Statements"], statement), All(mt940["Statements"], statement));
        string[] balance = ["Type", "Date", "Amount", "Currency"];
        Assert.Equal(All(camt["Balances"], balance), All(mt940["Balances"], balance));
        // Every format returns the same columns, so a workflow needs no branch.
        foreach (var name in new[] { "Statements", "Transactions", "Details", "Balances" })
            Assert.Equal(((DataTable)camt[name]).Columns.Cast<DataColumn>().Select(column => (column.ColumnName, column.DataType)),
                ((DataTable)mt940[name]).Columns.Cast<DataColumn>().Select(column => (column.ColumnName, column.DataType)));
    }

    [Fact]
    public void AnotherEncodingMustBeNamed()
    {
        var text = File.ReadAllText(Sample("statement.sta")).Replace("Account fee", "Gebühr");
        File.WriteAllBytes(At("a.sta"), Encoding.Latin1.GetBytes(text));
        Assert.Equal("The file does not match its encoding. Set Encoding, for example to iso-8859-1.",
            Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = At("a.sta") })).Message);
        foreach (var name in new[] { "iso-8859-1", "windows-1252" })
            Assert.Equal("Gebühr", ((DataTable)WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = At("a.sta"), Encoding = name })["Transactions"]).Rows[3]["Description"]);
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = At("a.sta"), Encoding = "none" }));
        File.WriteAllText(At("a.sta"), text, new UTF8Encoding(true));
        Assert.Equal("Gebühr", ((DataTable)WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = At("a.sta") })["Transactions"]).Rows[3]["Description"]);
    }

    [Fact]
    public void OtherFilesFail()
    {
        foreach (var text in new[] { "", "\n\n", "Date;Amount", "PK\u0003\u0004" })
            Assert.Contains("does not start like a camt, MT940 or BAI2 file", Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = Save(text) })).Message);
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = "" }));
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = Sample("statement.sta"), DefaultCurrency = "usd" }));
        Assert.Throws<FileNotFoundException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = At("none") }));
        using (var file = File.Create(At("large"))) file.SetLength(BankFile.MaxBytes + 1L);
        Assert.Contains("larger than 128 MiB", Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(new ReadBankStatement { FilePath = At("large") })).Message);
    }

    private CreatePaymentFile Create(DataTable table) => new()
    {
        FilePath = At("pay.xml"), Payments = In(table), MessageId = "RUN-1", DebtorName = "Example Company", DebtorIban = Iban, ExecutionDate = In(DateTime.Today.AddDays(1)),
        ExpectedCount = In<int?>(2), ExpectedTotal = In<decimal?>(100.51m)
    };

    [Fact]
    public void CreatesAFileOnce()
    {
        var create = Create(PaymentFileTests.Table());
        var outputs = WorkflowInvoker.Invoke(create);
        Assert.Equal((2, 100.51m), (outputs["Count"], outputs["Total"]));
        Assert.Contains($"<Dt>{DateTime.Today.AddDays(1):yyyy-MM-dd}</Dt>", File.ReadAllText(At("pay.xml")));
        Assert.Throws<IOException>(() => WorkflowInvoker.Invoke(create));
    }

    [Fact]
    public void AnEmptyInputIsNotSetAndAWrongOneStopsTheFile()
    {
        object Run(string id, PainVersion version) => WorkflowInvoker.Invoke(new CreatePaymentFile
        {
            FilePath = At("pay.xml"), Payments = In(PaymentFileTests.Table()), MessageId = id, DebtorName = "Example Company", DebtorIban = Iban,
            ExecutionDate = In(DateTime.Today.AddDays(1)), DebtorBic = "", DebtorTown = "", SchemaFile = "", Version = version
        })["Count"];
        Assert.Throws<ArgumentOutOfRangeException>(() => Run("RUN-1", (PainVersion)9));
        Assert.Throws<InvalidDataException>(() => Run("/", PainVersion.V03));
        Assert.Throws<InvalidDataException>(() => Run("", PainVersion.V03));
        Assert.Empty(Names);
        Assert.Equal(2, Run("RUN-1", PainVersion.V03));
    }

    [Fact]
    public void ReadsTheAnswer()
    {
        var path = Save("""
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:pain.002.001.10"><CstmrPmtStsRpt><OrgnlGrpInfAndSts><OrgnlMsgId>RUN-1</OrgnlMsgId>
            <OrgnlMsgNmId>pain.001.001.09</OrgnlMsgNmId><GrpSts>ACCP</GrpSts></OrgnlGrpInfAndSts></CstmrPmtStsRpt></Document>
            """);
        var outputs = WorkflowInvoker.Invoke(new ReadPaymentStatusReport { FilePath = path });
        Assert.Equal(("RUN-1", "ACCP", false, 1), (outputs["OriginalMessageId"], outputs["GroupStatus"], outputs["HasRejections"], ((DataTable)outputs["Statuses"]).Rows.Count));
    }

    [Fact]
    public void EveryLongLoopChecksForCancellation()
    {
        var stop = new CancellationToken(canceled: true);
        var order = new PaymentOrder("A", "B", Iban, null, null, null, DateTime.Today, false);
        var payments = PaymentCheck.Read(order, PainVersion.V09, PaymentFileTests.Table(), null, null, DateTime.Today, default);
        File.WriteAllText(At("a.bai"), "01,A,B,260101,0000,1,,,2/\n");
        Action[] work =
        [
            () => ReadBankStatement.Read(Sample("statement.xml"), null, null, stop),
            () => ReadBankStatement.Read(Sample("statement.sta"), null, null, stop),
            () => Mt940.Read([":20:A"], new(), stop),
            () => Bai2.Read(["01,A"], null, new(), stop),
            () => PaymentCheck.Read(order, PainVersion.V09, PaymentFileTests.Table(), null, null, DateTime.Today, stop),
            () => PaymentFile.Write(At("b"), order, payments, default, null, default, stop)
        ];
        Assert.All(work, one => Assert.ThrowsAny<OperationCanceledException>(one));
        Assert.Equal(["a.bai"], Names);
    }

    [Fact]
    public void ACancellationStopsAfterTheCurrentTransaction()
    {
        void Check(Action<StatementTables, CancellationToken> read)
        {
            using var stop = new CancellationTokenSource();
            var tables = new StatementTables();
            tables.Transactions.RowChanged += (_, _) => stop.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => read(tables, stop.Token));
            Assert.Equal(1, tables.Transactions.Rows.Count);
        }
        using var file = File.OpenRead(Sample("statement.xml"));
        Check((tables, stop) => Camt.Read(file, tables, stop));
        Check((tables, stop) => Mt940.Read([.. File.ReadAllLines(Sample("statement.sta"))], tables, stop));
        Check((tables, stop) => Bai2.Read(["01,A,B,260101,0000,1,,,2/", "02,A,B,1,260101,,USD,/", "03,1,/", "16,165,1,/", "16,165,1,/"], null, tables, stop));
    }

    [Fact]
    public async Task ACanceledWorkflowLeavesNoFile()
    {
        var table = PaymentFileTests.Table();
        for (int i = 0; i < 90_000; i++) table.Rows.Add("Example", OtherIban, 1m, $"P{i}");
        var create = Create(table);
        create.ExpectedCount = new();
        create.ExpectedTotal = new();
        var application = new WorkflowApplication(create);
        var completed = new TaskCompletionSource<ActivityInstanceState>();
        application.Completed = done => completed.TrySetResult(done.CompletionState);
        // A cancellation before the start is lost in the workflow runtime when an activity has arguments.
        using var idle = new SemaphoreSlim(0);
        application.Idle = _ => idle.Release();
        application.Run();
        Assert.True(await idle.WaitAsync(TimeSpan.FromSeconds(60)));
        application.Cancel();
        var state = await completed.Task.WaitAsync(TimeSpan.FromSeconds(60));
        // A fast machine can finish before the cancellation arrives.
        Assert.Equal(state == ActivityInstanceState.Canceled ? [] : ["pay.xml"], Names);
    }

    // The limits are high enough for a busy account and low enough for a job.
    [Fact]
    public void ReadsManyTransactionsAndStopsAtTheLimit()
    {
        const int count = 100_000;
        var text = new StringBuilder($":20:A\n:25:{Iban}\n:28C:1\n:60F:C260101EUR0,\n");
        for (int i = 0; i < count; i++) text.Append(":61:260101C0,01NTRFNONREF\n");
        var tables = Statement(text.Append(":62F:C260101EUR1000,\n").ToString());
        Assert.Equal([count, 1000.00m], tables.Statements.Values(0, "TransactionCount", "ClosingBalance"));
        var full = new StatementTables();
        var error = Assert.Throws<InvalidDataException>(() =>
        {
            for (int i = 0; i <= BankFile.MaxRows; i++) full.Add(full.Balances);
        });
        Assert.Contains("more than 1000000", error.Message);
    }
}
