![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Guardrails.Activities

Use four offline checks in a UiPath workflow that sends untrusted text to a model
or agent. The built-in checks run locally. They can miss malicious instructions
and flag ordinary text, so keep permissions and approval checks in the workflow.

Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) in
Studio and install this package. NuGet restores M.Super.Extensions and its
dependencies. Configure **Project Settings → Super Guardrails → Output policy**.
A blank policy blocks links and domains. Policy checks work without **Super Initialize**.

## Review a support ticket

1. Run **Screen Prompt Injection** on the ticket body. Branch on the verdict
   and send suspicious tickets for review before calling the model.
2. Use **Wrap Untrusted Text** to separate the ticket from your instructions.
   Keep the model's task in the trusted portion of the prompt.
3. Before using the reply, run **Check Output Policy**. For example, allow
   links only to approved support domains and reject replies that contain secrets.
   For structured replies, install
   [M.Super.Json.Activities](https://github.com/marius-bughiu/super-activities/tree/main/src/Super.Json.Activities)
   and run **Validate JSON Schema** against your expected format.
4. For a plain text preview, use **Sanitize Markup** on HTML or Markdown.
   Keep the preview in a plain text control. Independently authorize any
   action suggested in the reply.

## Protect workflow data

With **Super Initialize**, compatible enabled sinks can receive verdict records.
Without initialization, the activities emit a custom workflow tracking record.
Records carry metadata such as hashes, lengths, verdicts, rule IDs and scores.
They omit raw text. Other activities can still log or capture arguments.
Avoid logging the ticket, prompt and reply, and review access to the records.

See the [offline guardrails guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md)
for policy settings, evaluation results, limitations and how to use the checks
alongside UiPath AI Trust Layer guardrails. The package includes activity
reference pages under `content/docs`.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Guardrails.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
