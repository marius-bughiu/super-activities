# Audit records for AI calls

Super can write one record for each call to a model, a tool or an agent. The record says which job and
step made the call, which provider, model and tool it used and how it ended. It can add the tokens and the
cost that the provider reports, the result of a guardrail and an approval. By default, no text of the prompt or
the answer is in it.

There are two ways to write a record:

| You use | Do this |
| --- | --- |
| An activity of another vendor, such as UiPath GenAI, a connector or **HTTP Request** | Add [**Write AI Audit Record**](#record-a-call-in-a-workflow) after the call |
| Your own activity, extension or coded workflow | Call [`TryRecordAiCall`](#record-a-call-in-code) |

Nothing records AI calls on its own. The [Security Event Forwarder](security-events.md) also writes `ai.invoke`
when it sees a known AI activity, but it knows only the step. If you use both, count `ai.call`.

## Choose a destination

A record needs at least one destination that is turned on:

- **M.Super.Siem.Activities** writes it to the [security event files](security-events.md) if the operator of the
  machine turned them on. The [Windows event log and standard output](event-log.md) take only runs and tests by
  default. For AI records, the operator also sets `SUPER_SIEM_EVENT_LOG_ALL_EVENTS=true` or
  `SUPER_SIEM_STANDARD_OUTPUT_ALL_EVENTS=true`. This also lets in every other event, so check the size of the log.
- **M.Super.AppInsights.Activities** sends it as an event. So does any extension that implements
  `IRunRecordSink`.

A record goes once to each destination that takes AI records, with the same `security.id`. The settings
**Activity rules** and **Volume policy** do not remove it. If a rule hides the step with the level `Off` or `Summary`,
the record has its type and IDs, but not its name.

Check the setup with a real record. **Test Security Sink** can report success although the event log or the
output takes no AI records. A destination that only ETW listeners read never counts as accepted.

## Record a call in a workflow

1. Install **M.Super.Audit.Activities** and place **Super Initialize** first.
2. To get hashes of the prompt and the answer, bind an
   [HMAC credential](redaction-policy.md#bind-an-hmac-credential) for the project.
3. Put the AI activity in a **Try Catch** and set its **Continue on error** to **False**. After it, still in the
   Try, [look for hidden failures](#find-failures-that-the-activity-hides).
4. In the Catch, add **Write AI Audit Record** with the outcome **Failed** and then **Rethrow**. Bind
   **Error type** to `exception.GetType().FullName`.
5. After the Try Catch, add **Write AI Audit Record** with the outcome **Completed**.
6. Where a guardrail or a reviewer stops a call, add one with the outcome **Blocked**.
7. Start the name of each of these steps with `Private:` to
   [keep the texts out of the Robot's logs](#keep-the-texts-out-of-the-robots-logs).

Every path then has exactly one activity, and every run of the activity writes one record. The
[sample](../samples/ai-audit/README.md) shows this with a simulated model.

A missing record does not stop the job. **Accepted** is false, and the Robot log has a
[warning](diagnostics.md). Select **Require record** to fail the step instead. By then the
call has already been made.

### Find failures that the activity hides

**Write AI Audit Record** cannot see whether the call worked. It writes the outcome that you selected. Without
the following checks, a failed call can get a record that says `completed`.

- **Continue on error** keeps an exception from reaching the Catch. UiPath's **HTTP Request** has it
  [on by default](https://docs.uipath.com/activities/other/latest/developer/http-request). Look for the option
  on other activities too.
- A service can answer with an error status such as 429 or 500. UiPath does not document whether **HTTP Request**
  throws an exception then. Add an **If** after the call that throws one unless `StatusCode` of the response is
  from 200 to 299. If the response can be missing, test for that first.
- Some services report an error inside a successful response. Check the field that yours uses.

A **Throw** in the Try leads to the Catch, which writes the `failed` record. The sample does this.

### Map the output of UiPath activities

Pass only what the activity returns. Leave a field empty if there is no value for it.

If you know only at run time whether there is a value, use a variable of a nullable type for tokens, cost, duration
and decision time, such as `Nullable<Int64>`. The field is left out while the variable is empty. A plain
`Int64`, `Decimal` or `TimeSpan` variable that nobody set holds 0, and the record then says 0. A negative number and a
`DateTime` that nobody set are left out too.

| Field | [Content Generation](https://docs.uipath.com/activities/other/latest/integration-service/uipath-uipath-airdk-content-generation) of UiPath GenAI Activities |
| --- | --- |
| Input | The prompt that you passed |
| Output | **Top generated text** |
| Model | **Model name** that you selected |
| Response model | `model` in the **Content Generation** object |
| Response ID | `id` in that object |
| Input tokens, Output tokens | `promptTokens` and `completionTokens`, or `usage.prompt_tokens` and `usage.completion_tokens` |
| Provider | The activity does not name it. Use a fixed name such as `uipath`. |
| Cost | Not reported |

The names come from UiPath's documentation and its
[example of a response](https://docs.uipath.com/studio-web/automation-suite/2.2510/user-guide/your-first-api-workflow).
We have not run the activity. Check the object in your tenant. If a connector reports only a total, leave
both token fields empty.

## Record a call in code

Create one `AiCall` for each call, fill it in while the call runs and report it in a `finally` block. An exception
then leaves **Outcome** unset, which the record shows as `failed`.

```csharp
var call = new AiCall { Operation = "chat", Provider = "openai", Model = model, Input = prompt };
try
{
    var answer = Ask(prompt);
    call.Output = answer.Text;
    call.InputTokens = answer.InputTokens;
    call.OutputTokens = answer.OutputTokens;
    call.Outcome = AiCallOutcome.Completed;
}
catch (Exception error)
{
    call.ErrorType = error.GetType().FullName;
    throw;
}
finally { SuperExtensions.TryRecordAiCall(context, this, call); }
```

| Caller | Method |
| --- | --- |
| Activity | `SuperExtensions.TryRecordAiCall(context, this, call)` |
| Extension, inside a callback | `SuperExtensions.TryRecordAiCall(context, call)` |
| Coded workflow or other C# code | `SuperCode.TryRecordAiCall(call)`, or the method of the same name on a `CodedRun` |

- The [MCP activities](mcp.md#follow-each-call) report their calls this way. You do not need to add a record.
- [Run Coding Agent](coding-agents.md#follow-each-run) does the same with one record for each run.
- An activity package needs only **M.Super.Extensions**. It does not reference Audit or Siem.
- The method returns `false` if no destination accepted the record. It never throws because of the record.
  Throw an exception yourself if your activity must not go on without one.
- The same object produces one record at most, so a `catch` and a `finally` block can both report it. The first
  report describes the call. If no destination accepted it, the next report offers the same record again. Use a new
  object for a retry, which is another call.
- `ErrorType` takes a class name or an error code. A value with a space, a quotation mark, a slash or a letter
  outside of ASCII is left out, so that no message gets into the record.
- Set `Canceled` when the job or a timeout canceled the call. In an `AsyncCodeActivity`, report the call in
  `EndExecute`, which also runs after a cancellation.
- Set `Blocked` when a rule, a guardrail, a budget or a reviewer stopped the call.
- In an activity with secret or personal inputs, implement `ISuppressArgumentCapture` to keep them out of
  automatic telemetry. The record does not depend on it.

## What a record contains

The [record format](telemetry/security/1.2.0.md#ai-calls) lists each field, and there is a
[JSON schema](telemetry/security/1.2.0.schema.json) and an [example](telemetry/security/examples/ai.json).
It is the same format as that of security events, with the event name `ai.call`. The names of the model, tokens
and tool are those of the [OpenTelemetry conventions for generative AI](https://github.com/open-telemetry/semantic-conventions-genai/releases/tag/v0.1.0)
0.1.0, which are still in development.

Super counts no tokens and estimates no cost for a record. A field that is missing means that nobody reported it.
With **M.Super.Governance.Activities** each record also counts in the [AI usage and the budgets](ai-usage.md) of the job. A
record right after a step that Super counts anyway is not a second call. The guide says
[how Super tells](ai-usage.md#audit-records-for-a-listed-activity) and when the count can be too low.

`activity.path` has the display names from the root of the workflow to the step. `activity.id_ref` is the ID
from the XAML file. The ID can get lost when the workflow is compiled. We have
[not checked](robot-compatibility.md#verify-ai-audit-records-on-a-licensed-test-robot) this on a Robot, so do not rely on it.

## Prompts and answers

- **By default** no text is written, and neither is its length. [Previews](#turn-on-previews) change that.
- **With a key** the record has an HMAC-SHA-256 of the exact text. It uses the key of the project's
  [redaction policy](redaction-policy.md) in the mode `hmac`. **Hash for Join** in
  [M.Super.DataProtection.Activities](data-protection.md#create-a-join-key) gives the same value for the same text and
  key. You can therefore check later whether a prompt that you kept elsewhere belongs to a record.
- **Without a key** the hashes are left out and `ai.hash_state` says `no_key`. A plain SHA-256 would look safe, but
  anyone can hash a list of likely texts, such as `yes`, `no` and all order numbers, and compare.
- **Rotate the key** together with the ID of the policy. `ai.redaction_id` tells you which key belongs to a hash.
- If the policy uses `hmac` and its credential is missing, Super does not start for the job. Then there is no
  record either. Select **Fail the job if Super can't attach** if that must stop the job.

Two equal texts have the same hash. Whoever has the key can test guesses, so protect it like the texts.

### Keep the texts out of the Robot's logs

This page is about Super's records. The Robot is separate. At the Verbose level it can record the arguments of any
activity, so **Input** and **Output** of **Write AI Audit Record** can put the whole prompt and answer into its log.
[UiPath describes](https://docs.uipath.com/studio/standalone/2026.10/user-guide/protecting-sensitive-information)
how to prevent that:

- Start the step name with `Private:`, as the sample does. The `excludedLoggedData` list in `project.json`
  contains `Private:*` by default.
- Or select **Private** in the properties of the activity. Cross-platform projects do not have this option.

The record is still written, with its hashes and without previews. Protect the AI activity and each **Assign** with
the same texts in the same way. We have not checked this on a Robot.

### Turn on previews

Set the project setting **AI text previews** or `SUPER_EXTENSIONS_AI_PREVIEWS=true`. Each record then has up to 256
characters of the input and the output after redaction. Redaction finds known patterns, such as card numbers and
email addresses. It does not recognize every name or every secret. Turn previews on only for a process whose texts may
be stored where the records go.

The [MCP activities](mcp.md#follow-each-call) never write previews.
[Run Coding Agent](coding-agents.md#follow-each-run) writes none either.
There is no preview for a step that is **Private** or excluded from logging, or inside such a container. To get
previews, the step needs a name without `Private:`, and the Robot's Verbose log can then contain the texts. If the
redaction policy has `allowListOnly`, add `AiInput` and `AiOutput` to its `properties`.

### Approvals

**Approver**, **Decision** and **Decision time** describe who allowed the call. The caller supplies them, and Super
does not check them. The default redaction masks an email address. Use a user name or an ID, or the mode `hmac`,
which turns the address into a hash that you can join.

## Limits

- The records are as complete as the calls to the activity or the method. A call that nobody reports has no record.
- A job that is killed during a call leaves no record of it. The same holds when a workflow is canceled during a call
  and you use **Write AI Audit Record**, because the next step no longer runs. An activity that reports its own
  call does not have this gap.
- **Accepted** means that a queue took the record. Read the [delivery counters](diagnostics.md) in the run summary.
- The files are plain text. Whoever can write to them can change a record. The [audit trail](audit-trail.md)
  keeps a signed copy of the same records in which a change shows.
- Outcome, provider, model, tokens and cost are what the caller passed. Super does not ask the provider.

## Use the records as evidence

> The records can serve as evidence. They do not make a system compliant, and this page is not legal advice. Whether
> a rule applies to your process and what satisfies it needs a qualified review.

| Question of a reviewer | Fields |
| --- | --- |
| Which system acted, when and for how long? | `security.time`, `job.key`, `service.name`, `service.version`, `activity.path`, `ai.duration_ms` |
| Under which identity? | `user.name`, `robot.name`, `host.name` |
| Which model or tool was used? | `gen_ai.provider.name`, `gen_ai.request.model`, `gen_ai.response.model`, `gen_ai.tool.name`, `ai.server` |
| Is this the prompt or answer of that call? | `ai.input_hash`, `ai.output_hash`, `ai.redaction_id` |
| Did it fail, and was it stopped, as the workflow reported it? | `ai.outcome`, `ai.error_type`, `ai.verdict` |
| Who approved it? | `ai.decision`, `ai.approver`, `ai.decision_time` |

These texts ask for logs. They are starting points for a review:

- [Article 12](https://ai-act-service-desk.ec.europa.eu/en/ai-act/article-12) of the EU AI Act requires that high-risk AI
  systems allow the automatic recording of events over their lifetime.
  [Article 26(6)](https://ai-act-service-desk.ec.europa.eu/en/ai-act/article-26) requires deployers of such systems to
  keep the logs that are under their control for at least six months, unless other law says otherwise. The
  [official timeline](https://ai-act-service-desk.ec.europa.eu/en/ai-act/timeline/timeline-implementation-eu-ai-act)
  shows when these rules apply. The security event files keep seven days
  [by default](security-events.md#settings), so collect them.
- ISO/IEC 42001:2023 describes a management system for AI. Its Annex A has a control for event logs. We had no access to
  the text of the standard. Check the control in your copy.
