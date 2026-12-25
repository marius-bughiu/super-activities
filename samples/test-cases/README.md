# Test cases

Three workflows use the [testing activities](../../docs/testing-activities.md) together with UiPath's
**Verify Expression**. They need no network and no credentials. Each one begins with **Super Initialize**, because the
rule SUPER-001 checks test cases too.

| Test case | Shows |
| --- | --- |
| [CompareOrders.xaml](CompareOrders.xaml) | **Diff Data Tables** with a key column, an ignored column and a tolerance of one cent |
| [CheckInvoice.xaml](CheckInvoice.xaml) | **Verify Snapshot** with [a JSON file](Snapshots/invoice.json) and an ignored time |
| [RetryOrder.xaml](RetryOrder.xaml) | **Inject Fault** fails two attempts. **Check Activity Runs** finds three attempts and one sent order. |

## Run them

1. Create a Visual Basic project. Install `UiPath.Testing.Activities`, `M.Super.Testing.Activities`,
   `M.Super.Diagnostics.Activities` and `M.Super.Activities`.
2. Copy the three workflows and the folder `Snapshots` into the project. Turn each workflow into a test case with
   **Convert to Test Case** in the [Project panel](https://docs.uipath.com/studio/standalone/latest/user-guide/application-testing-test-cases).
3. Turn on **Project Settings > Super Extensions > Test profile** for RetryOrder. Without it the test case fails with the
   message that there is no recording.
4. Run the test cases. Change a value in `Snapshots/invoice.json` and run CheckInvoice again to see a diff.
5. Turn the test profile off before you publish the project as a process.

In your own test case, replace the step that begins with "When" with **Invoke Workflow File** and your workflow.

The [tests](../../tests/Super.Testing.Activities.Tests/SampleTests.cs) run all three files. They use a stand-in for Verify
Expression. A run with the real package in Studio is a [live check](../../docs/robot-compatibility.md#check-the-testing-activities).
