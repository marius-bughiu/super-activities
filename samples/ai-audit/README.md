# Write one audit record for each AI call

[Main.xaml](Main.xaml) shows where to put [Write AI Audit Record](../../docs/ai-audit-records.md) around a call to a
model. The model is simulated, so the sample needs no account and sends nothing.

| `in_Simulate` | What happens | Record |
| --- | --- | --- |
| `completed` | The step returns an answer | `completed`, with tokens, duration and an approval |
| `failed` | The step throws an exception, which the workflow passes on | `failed`, with the exception class |
| `rejected` | The model answers with status 429, which raises no exception. The workflow checks the status and throws one. | `failed` |
| `hidden` | The call fails without an exception or a response, as with **Continue on error**. The same check finds it. | `failed` |
| `blocked` | A guardrail refuses the prompt and there is no call | `blocked`, with the verdict |

The three recording steps start with `Private:`, which keeps their inputs out of the
[Robot's own Verbose log](../../docs/ai-audit-records.md#keep-the-texts-out-of-the-robots-logs).

## What the repository tests

After the [Release build](../../CONTRIBUTING.md#build-and-test), run this from the repository root.

```sh
dotnet test tests/Super.Siem.Activities.Tests -c Release -f net10.0 --no-build --filter FullyQualifiedName~AiRecordTests
```

[AiRecordTests](../../tests/Super.Siem.Activities.Tests/AiRecordTests.cs) runs the workflow once for each value with the
[Security Event Forwarder](../../docs/security-events.md) and a Robot stand-in. It expects one line in the file, checks it
against the [schema](../../docs/telemetry/security/1.2.0.schema.json) and checks that no text of the prompt or the answer
is in it. The sample has not run on a licensed Robot.

## Run it on a test Robot

1. Create a Windows or cross-platform project in a test folder. Install `M.Super.Audit.Activities` and
   `M.Super.Siem.Activities` and use **Main.xaml** as the entry point.
2. Set `SUPER_SIEM_ENABLED=true` and set `SUPER_SIEM_FILE_DIRECTORY` to an empty private folder in the environment of the
   test Robot. Restart the Robot.
3. Run one job for each value of `in_Simulate`, with a made-up text in `in_Prompt`.
4. Open the newest `super-security-*.jsonl` file after each job. Expect one line with `ai.call`.
   `ai.hash_state` is `no_key`.
5. Bind an [HMAC credential](../../docs/redaction-policy.md#bind-an-hmac-credential) and run a job again. The line now has
   `ai.input_hash` and `ai.output_hash`.

To use it with a real model, replace the steps in **Replace this with your AI activity** and bind the fields as in the
[mapping table](../../docs/ai-audit-records.md#map-the-output-of-uipath-activities). Set **Continue on error** of your
activity to **False**. Keep the step **Did the call fail without an exception?** and set `status` from the
response, or change its condition to the way your activity
[reports a failure](../../docs/ai-audit-records.md#find-failures-that-the-activity-hides).
