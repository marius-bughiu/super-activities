## Placement

Put one side effect into **Body**, for example the steps that post an invoice. Set **Key** to a text
that is the same in every attempt, such as the invoice number and the name of the step. When a job
finishes the body, later jobs with this key skip it until **Retention** ends.

Bind **Connection string** to the password output of **Get Credential**. SQL Server and PostgreSQL
need the [table of this package](../overview.md#connect-to-a-server). Azure Blob is not supported.

## The step can still run twice

A crash between the side effect and the end of the body leaves the key free. The next job then
repeats the step. Send the same key to the target system if it accepts idempotency keys, and make the
side effect the last step of the body.

## Key scope

- **Global** shares the key between all jobs on this server and database.
- **Queue item** limits it to one item. Bind **Queue item** to its reference, which a retry
  keeps, and put the queue name into **Key**, such as `Invoices/post`. The scope then refuses an item without a
  reference. The ID of the item is different for each retry.
- **Job** limits it to one job. A job with another ID runs the step again.

## Other jobs

When another job is working on the step, the scope waits up to **Wait timeout**. It skips the body if
that job succeeds and runs it if that job fails. After the timeout it throws `StepInProgressException`.

The scope renews its claim while the body runs. If the job is killed, another job can take over after
**Lease duration**. If the claim is lost, the scope cancels the body and throws `LeaseLostException`,
as [Lock Scope](LockScope.md) does. If the body fails or is canceled, the key is free at once.

The job continues when the result cannot be recorded. The job log then has an error, and the step
can run again if the job is repeated.

## Outputs

Bind **Outputs** to a `Dictionary(Of String, Object)` variable and fill it in the body. A skipped scope
returns the stored values in it, or an empty dictionary if there are none. **Skipped** tells you
which case it was.

The server stores the values as readable text. They can be personal data, so store IDs instead. Only
strings, numbers, Booleans and dates are accepted, up to 16 KB in total. Quotes and backslashes count
twice and letters such as `ü` six times. Secret types and names such as `Password` or `ApiKey` throw
`StepOutputException`, but the step still counts as done. The names in the project setting **More sensitive
names** of `M.Super.Extensions` are refused too. The rest of its redaction policy does not apply to outputs.

## Minimal XAML

Assign the password output of **Get Credential** to `connection` first. Replace the empty
Sequence in the body with your steps.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="connection" />
  </Sequence.Variables>
  <super:RunOnce Provider="Redis" ConnectionString="[connection]" Key="INV-4711/post">
    <super:RunOnce.Body>
      <ActivityAction>
        <Sequence DisplayName="Post the invoice" />
      </ActivityAction>
    </super:RunOnce.Body>
  </super:RunOnce>
</Sequence>
```
