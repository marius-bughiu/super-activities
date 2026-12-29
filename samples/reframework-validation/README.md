# Validate orders in a REFramework process

[Main.xaml](Main.xaml) is a Visual Basic entry workflow with four synthetic orders. It
shows two places where a transactional process needs a check.

- [Validate Data Table](../../src/Super.Activities/Documentation/activities/ValidateDataTable.md)
  checks the whole file before the first transaction. It separates valid orders from
  rejected ones.
- [Validate Arguments](../../src/Super.Activities/Documentation/activities/ValidateArguments.md)
  checks the values that one transaction read from another system. Invalid values raise
  UiPath's business exception.

The loop catches exceptions in the same order as REFramework. `BusinessRuleException`
comes first and ends the transaction. Any other exception allows one more attempt.

## Run it

1. [Set up the local build](../README.md) of `M.Super.Activities`. The typed Catch
   also needs `UiPath.System.Activities` for `UiPath.Core.BusinessRuleException`.
   The [in-process checks](../../docs/robot-compatibility.md) include version 24.10.11.
2. Use the supplied **Main.xaml** as the entry point and run it. It simulates the file and
   the customer system.
3. Compare the lines in the Output panel.

   ```text
   1004 rejected: "CustomerId" [required] The value is missing. "Amount" [number] The value must be at least 0.01. "DueDate" [date] The value must be a date such as 2026-12-31.
   1001 attempt 1: Successful
   1002 attempt 1: Business. Validate Arguments found 1 problem. "customerIban" [iban] The IBAN check digits do not match.
   1003 attempt 1: Application. The customer system did not answer.
   1003 attempt 2: Successful
   ```

| Order | Situation | Result |
| --- | --- | --- |
| 1001 | Every value is valid. | Successful after one attempt |
| 1002 | The IBAN of the customer has a typing error. | Business exception after one attempt. Another attempt would find the same IBAN. |
| 1003 | The customer system is down for a moment. | Application exception, then successful |
| 1004 | Three values in the file are wrong. | Never becomes a transaction. One line names all three reasons. |

## Move the steps into REFramework

1. Add **Validate Data Table** after the step that reads your file, for example in
   `GetTransactionData.xaml`. Keep **Throw on invalid** off there. Only the **Process
   Transaction** state of the template handles business exceptions separately. Use
   **Valid rows** as the transaction data and send **Error rows** to the owner of the file.
2. In `Process.xaml`, read the values that the transaction needs into variables. Add
   **Validate Arguments** before the first step that changes something. Keep **Throw on
   invalid** on. The template sets the status **Failed** with the error type **Business** and
   uses the exception message as the reason. Leave **Include rejected values** off to keep
   the values out of that reason.
3. Remove your own retry logic for these errors. If you use
   [Retry With Backoff](../../src/Super.Activities/Documentation/activities/RetryWithBackoff.md)
   in a transaction, it does not repeat a failed validation.

## Check queue items with a schema

Neither activity is meant for the content of a queue item. Give the queue a
[JSON schema in Orchestrator](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions),
which checks each item when it is added. To check an item in the workflow before that, use
[Validate JSON Schema](../../src/Super.Json.Activities/Documentation/activities/ValidateJsonSchema.md)
as the [dispatcher sample](../json-dispatcher/README.md) does.

The automated tests compile this workflow and compare its output with the lines above. The
[run in REFramework with a real queue](../../tools/robot-checks/validate/README.md#reframework-with-a-queue)
is still pending.
