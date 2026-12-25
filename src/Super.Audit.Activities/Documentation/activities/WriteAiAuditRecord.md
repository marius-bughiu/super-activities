## Placement

Place **Super Initialize** first in each XAML entry point and test case
for **SUPER-001**. The record also needs a destination: the security event files
of **M.Super.Siem.Activities** or an enabled **M.Super.AppInsights.Activities**.
The Windows event log and standard output take AI records only if the operator
sets `SUPER_SIEM_EVENT_LOG_ALL_EVENTS` or
`SUPER_SIEM_STANDARD_OUTPUT_ALL_EVENTS` to `true`.

Use this activity for AI calls that another activity makes, such as HTTP
Request, a GenAI activity or a connector. Put the call in a **Try Catch**.
Place one **Write AI Audit Record** with the outcome **Failed** and a
**Rethrow** in the Catch, and one with **Completed** after the Try Catch. Each
call then has exactly one record. Select **Blocked** when a guardrail or a
reviewer stopped the call.

The activity writes the outcome that you select. It cannot see a failure that
the AI activity hides. Set **Continue on error** of that activity to **False**.
It is on by default in HTTP Request. In the Try, also check the status code or
the error field of the answer and throw an exception if it reports a failure.

## Prompts and answers

Bind **Input** and **Output** to the exact texts. By default they do not appear
in the record. It contains a keyed hash of each one when the project uses the `hmac`
mode of the redaction policy. Hash for Join in M.Super.DataProtection.Activities
creates the same hash. Without a key the record has no hash and says `no_key`.
The project setting **AI text previews** adds up to 256 redacted characters of
each text. A short text can then appear in full.

The Robot itself can record arguments at the Verbose level. Start the name of
this step with `Private:` to keep both texts out of its log. The hashes stay.
Previews are not written for such a step.

Other properties are written as text after redaction. Never bind a prompt, an
exception message or a credential to them. **Error type** is left out unless it
looks like a class name or an error code.

## Tokens and cost

Pass only what the answer reports and leave the rest empty. The record then has
no such field. If a value can be missing at run time, bind a variable of a
nullable type, such as `Nullable<Int64>`. A plain number variable that nobody
set is 0, and the record says 0. The activity does not count or estimate anything.

## AI usage

With **M.Super.Governance.Activities** each record also counts as an AI call. If Super
already counted the AI step before it, the record adds its tokens and cost to
that call instead. Place the record after its step and before the next AI step.
After a Document Understanding step set **Operation** to `document`. If a model
step without a record comes before a call that Super does not see, the
record of that call can be taken for that of the step. The count is then one too low. The
[AI usage guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md#audit-records-for-a-listed-activity)
has the exact rules.

## If no record is written

**Accepted** is false and the job goes on. Turn on **Require record** to fail
with `InvalidOperationException` instead. Accepted means that a queue took the
record. Delivery can still fail.

## Minimal XAML

```xml
<audit:WriteAiAuditRecord Outcome="Completed" Provider="openai" Model="example-model"
    xmlns:audit="clr-namespace:Super.Audit.Activities;assembly=Super.Audit.Activities" />
```
