# Offline checks for model inputs and replies

Install **M.Super.Guardrails.Activities** in a Windows or cross-platform project.
The four activities run without a model, API key, network service or Super Initialize.
For projects enforcing SUPER-001, put **Super Initialize** first in each entry point.

Use these steps when a workflow passes outside text into a prompt, especially
when the call uses a provider SDK or HTTP client outside UiPath's managed service.
A text check cannot grant authority. Constrain tools, authorize each action in
the workflow and require approval for high-impact operations.

## Route a support ticket

1. Set **Screen Prompt Injection → Text** to the ticket body. Bind **Flagged**,
   **Score** and **Matched rules**. If flagged, keep the ticket out of the model
   call and route it to a reviewer. Screening reports a decision. It does not
   interrupt a workflow automatically.
2. Run **Wrap Untrusted Text** on an accepted ticket. Include **Wrapped text**
   as data in the request. Keep the task, permitted operations and recipient
   list in a trusted, separate instruction.
3. Run **Check Output Policy** on the original plain text reply. If **Allowed**
   is false, withhold the reply. Route using **Violations**. Avoid logging
   the input. Check before removing links so a prohibited destination is visible
   to the policy.
4. For a structured reply, install **M.Super.Json.Activities** and use
   [Validate JSON Schema](../src/Super.Json.Activities/README.md) with a schema
   controlled by the workflow. Require the exact expected properties and types,
   check **Is valid** and apply the output policy to relevant string fields.
   Independently verify account numbers, permissions and destinations. Guardrails
   includes no schema validator.
5. For a preview, run **Sanitize Markup** and display **Plain text** in a text-only
   control. Never run the result as a command, script, prompt instruction or URL.

## What screening detects

The [built-in rules](../src/Shared/Guardrails/PromptScreening.cs) look for changes
of task or role, attempts to override a prior instruction, requests for private
instructions, channel markers, tool commands and some forms of hidden text.
They normalize Unicode and whitespace for matching. A rule can match an ordinary
instruction in a support ticket. Novel wording, other languages, encoding,
content spread across messages and instructions inside images can escape detection.

The highest matching score wins. **Flagged** is true at 0.5 or above.
Scores express relative concern. A score of 0.8 does not imply an 80% likelihood.
An input above 65,536 UTF-16 code units, a normalization overflow, invalid Unicode
or a matching timeout triggers review. Use fixed rule IDs for routing. Never
infer that an empty list makes it safe to follow a document's instructions.

**The [published evaluation](../tools/guardrails/README.md) detected 25 of 60
injections (41.67%) and flagged 0 of 56 benign examples.** That leaves 35 missed
injections in this small English and German test set. CI reruns the pinned
[deepset split](../tools/guardrails/data/README.md) offline and rejects a decrease
in detection or an increase in false positives of more than one percentage point.
Use additional examples from your own workflow before relying on these signals.

### Use a second classifier

An optional trusted implementation can run an existing local model. Supply an
`IPromptClassifier` through **Classifier**, or register it as a workflow host
extension. An explicit binding wins. For example, an adapter for an existing
classifier can delegate the score to a host function.

```csharp
using Super.Guardrails.Activities;

public sealed class LocalReview(Func<string, double> evaluate) : IPromptClassifier
{
    public double Score(string text) => evaluate(text);
}
```

The classifier receives the **original text**. Only use an approved provider.
The call is synchronous. Bound execution time, avoid logging and enforce any
required network policy in the adapter. Super ships no remote provider.
A classifier may raise a score. It cannot lower an existing score. An invalid
result, exception or explicit null classifier gives `prompt.classifier-error`
and score 1. The input safety limits are applied before invoking a classifier.

### Keep outside text separate

Wrap Untrusted Text places a short instruction before the data, chooses a fresh
128-bit random delimiter and prefixes each whitespace-separated token with a
marker derived from it. Whitespace is preserved. Markers add tokens to a model
request and can affect accuracy. They provide visible boundaries only. The model
can still follow outside instructions. Review [OWASP's guidance on separating
untrusted content and restricting capabilities](https://genai.owasp.org/llmrisk/llm01-prompt-injection/).

## Set the output policy

Open **Project Settings → Super Guardrails → Output policy**. The setting key is
`Super.Guardrails.OutputPolicy`. A blank entry blocks recognized URLs and domains,
checks for sensitive values and limits replies to 8,192 UTF-16 code units.
All JSON fields are optional. A policy can look like this.

```json
{
  "maxLength": 1200,
  "allowedDomains": ["status.example"],
  "allowedUrls": ["https://help.example/support"],
  "secretPatterns": ["INTERNAL-[0-9]{6}"]
}
```

| Violation | Meaning |
| --- | --- |
| `output.length` | Reply exceeds `maxLength`. Set a limit from 1 through 65,536. |
| `output.url` | A recognized link or domain is malformed or outside the allow-list, or matching timed out. |
| `output.sensitive` | A [shared detector](../src/Super.Extensions.Abstractions/RedactionDetectors.cs) matched or its safety budget was exhausted. |
| `output.invalid-policy` | The reader failed, Super settings were disabled, or the policy is invalid. |

Invalid configuration or excess length stops the check early. The two other
violations can occur together. Check the [configuration precedence](configuration.md)
when a deployment overrides Project Settings. Keep the JSON within 16,384 UTF-16
code units. Unknown fields and duplicate keys are errors.

- Each destination list holds up to 64 entries. `allowedDomains` permits a bare,
  case-insensitive ASCII hostname and simple HTTPS links to that exact host.
  Subdomains need separate entries. `allowedUrls` adds individual HTTPS URLs
  matched exactly, including case. Each URL may contain up to 2,048 characters.
- Use fully qualified domain names. No wildcards, IP addresses, Unicode or
  punycode names, credentials, explicit ports, queries or fragments. Simple
  paths support ASCII letters, digits, slash, dot, underscore, hyphen and tilde.
  Empty internal segments and dot segments are rejected.
- The check recognizes tokens in whitespace-delimited prose. Dotted filenames can
  resemble domains. Markup, redirects, encoding and obfuscation can hide a
  destination. Parse and authorize the actual target separately before navigation.
- `secretPatterns` adds up to eight trusted .NET regular expressions of up to
  512 characters each to the detectors used by [telemetry redaction](telemetry-capture.md).
  The defaults cover several credential formats, email addresses, payment cards
  and IBANs. Never put actual secrets in the policy. Arbitrary personal data and
  unfamiliar credential formats may go undetected.

## Preview HTML and Markdown

[Markdig](https://github.com/xoofx/markdig) parses Markdown.
[AngleSharp](https://github.com/AngleSharp/AngleSharp) parses the resulting HTML
without a resource loader or scripting engine. The activity discards images,
link destinations, scripts, styles, forms, frames and other active elements.
It preserves ordinary link labels, removes common URL text and collapses whitespace.
It does not evaluate CSS. Some hidden text and plain domain names can remain.
The preview is untrusted plain text. A control that automatically recognizes
links can make it clickable again.

Wrapping and previewing reject text longer than 65,536 UTF-16 code units with
`ArgumentOutOfRangeException`. Previewing raises `FormatException` if conversion
fails or intermediate HTML exceeds 524,288 code units.

## Decision records

Without an active Super dispatcher, a host can subscribe to the WF custom
tracking record `io.github.marius_bughiu.super.ai.guardrail`. With an active
dispatcher, enabled [record sinks](job-provenance.md#delivery-and-privacy)
receive the same event through their explicit queues. No sink is installed
by Guardrails. The [global disable switch](configuration.md) suppresses records.

`Record` is a JSON string with `type`, `schemaVersion` (`1.0.0`), UTC `eventTime`,
`workflowInstanceId` and `data`. The payload includes a fixed operation
(`screen`, `wrap`, `output` or `sanitize`), verdict, optional score, rule IDs,
`inputLength` and `inputSha256`. Transforms include `outputLength` and
`outputSha256`. Lengths count UTF-16 code units. Digests are lowercase SHA-256
of UTF-8 text. No raw text, classifier messages or matched values enter the record.
This contract can feed the [AI audit work](https://github.com/marius-bughiu/super-activities/issues/44).

Hashes permit correlation and guessing of predictable values. Restrict access
and retention. Super suppresses argument capture on these activities and their
child expressions. Other activities, a custom classifier, host tracing, workflow
persistence and the model provider can still retain the original data.

## Use with UiPath controls

UiPath's [AI Trust Layer policy](https://docs.uipath.com/automation-ops/automation-cloud/latest/user-guide/settings-for-ai-trust-layer-policies)
governs managed models. [Agent guardrails](https://docs.uipath.com/agents/automation-cloud/latest/user-guide/guardrails)
can apply centrally and to individual agents. Keep applicable controls enabled.
Confirm which route each model call takes, especially for direct HTTP and SDK
calls. These local activities run only where the workflow explicitly invokes them.
