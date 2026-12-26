# Find a payment in a bank statement

[CheckStatement.xaml](CheckStatement.xaml) shows **Read Bank Statement** in Visual Basic. It needs no network and no
credentials. All names, accounts and amounts are invented.

| File | Content |
| --- | --- |
| [statement.xml](statement.xml) | A camt.053 statement with four transactions |
| [statement.sta](statement.sta) | The same statement as MT940 |

## Run it

1. Create a Visual Basic project for Windows or cross-platform. Install `M.Super.Banking.Activities`. Copy the three
   files into it.
2. Call `CheckStatement.xaml` with **Invoke Workflow File**. Pass one of the statements as `in_StatementFile` and
   `INV-2026-001` as `in_Reference`.
3. Bind `out_Paid` and `out_ClosingBalance` to Decimal variables. Both files give 1250.00 and 1884.55.

The [test](../../tests/Super.Banking.Activities.Tests/SampleTests.cs) runs the workflow with both files. The
[guide](../../docs/bank-files.md) describes the tables.
