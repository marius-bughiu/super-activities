# Redact workflow telemetry

Keep capture off unless you need specific inputs. For regulated workloads, require
an allow-list and review representative output with synthetic values. Detectors can
miss personal information and can flag ordinary identifiers. They run offline.

A [signed policy](signed-policy.md#settings-with-their-own-rule) can add patterns and make this policy stricter for all robots.

## Permit a small set of fields

In **Project Settings → Super Extensions**, set **Redaction policy** in the relevant
Debug and Run profiles. This example drops fields containing detected values.
It also limits explicit Track Event properties to `Region` and `OrderRef`.

```json
{
  "id": "orders-v1",
  "mode": "drop",
  "allowListOnly": true,
  "properties": ["Region", "OrderRef"],
  "patterns": ["CUSTOMER-[0-9]{6,12}"]
}
```

Set **Activity rules** separately to permit captured arguments. For example, permit
only `Text` on a Write Line named `Public status`.

```json
[
  {"type":"System.Activities.Statements.WriteLine","displayName":"Public status","arguments":["Text"]}
]
```

The first matching [activity rule](activity-rules.md) wins. It can also use a retained
`idRef`. Under `allowListOnly`, missing lists allow no arguments or explicit properties.
A nonempty property list restricts explicit properties even without `allowListOnly`.
Names are case-sensitive. Permission never overrides [sensitive names, types, Private,
project exclusions or the capture switch](telemetry-capture.md). Activity identity,
state and workflow correlation fields remain available. Exclude `ExceptionMessage` in
**More sensitive names** to suppress [fault text](workflow-events.md#faults) entirely.

## Select the replacement

A blank policy selects `super-v1`, `mask`, with `allowListOnly` off. All fields are optional.
Use a public policy ID starting with an ASCII letter followed by up to 62 letters,
digits, dots, underscores or hyphens. Change it when you change the rules or rotate keys.

| Mode | Result for a detected value |
| --- | --- |
| `mask` | `Pay 4111 1111 1111 1111` becomes `Pay 411111******1111`. Other matches become `[redacted]`. |
| `drop` | Omit the argument, explicit property or fault message. A match anywhere in an event name, including inside JSON, suppresses the event. A detected JSON property leaf becomes `null`. Required activity labels use a marker. |
| `hmac` | Replace each match with `[hmac:<64 lowercase hex characters>]`. Identical matched UTF-8 bytes and the same credential give the same token. Spacing and case matter. |

The policy is a JSON object of at most 16,384 UTF-16 code units. Unknown fields,
duplicate fields, invalid patterns and missing HMAC credentials block delivery.
Super Initialize follows the configured attachment failure behavior. A standalone
Track Event also skips delivery on invalid settings. A later successful initialization
can replace a failed binding. See [configuration sources and precedence](configuration.md).

### Bind an HMAC credential

1. Store the Base64 encoding of 32 random bytes in the password of a credential asset.
   Limit readers to the jobs that need to join records.
2. Set **Redaction policy** to `{"id":"orders-v2","mode":"hmac","allowListOnly":true}`.
   Supply the reviewed lists for your use case.
3. Set **Redaction credential asset** to `asset:BillingKey`. Pass the retrieved
   SecureString under `BillingKey` in **Credentials** on Super Initialize, or register
   an `IConfigurationAssetProvider` that fetches that credential. The provider is trusted
   to return only approved values. Super does not contact Orchestrator itself.
4. Verify `redactionId` on the [startup line](diagnostics.md) or inspect
   `RedactionPolicyId` with **Get Super Status**. Rotate the key and ID together.
   Old tokens cannot be joined to the new series using token equality alone.

To find the records of a known value, create the same token in a workflow with
[Hash for Join](data-protection.md#create-a-join-key).

The resolver requires an asset reference even in an environment variable. Keep literal
keys out of packages, XAML, settings, logs and the plain Configuration dictionary.
The runtime uses [.NET HMACSHA256](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.hmacsha256.hashdata?view=net-6.0)
and clears temporary byte buffers. Managed strings can live until collection.
Treat tokens as sensitive. Anyone holding the key can test guesses about predictable
values such as short PINs. See [Microsoft's redaction guidance](https://learn.microsoft.com/en-us/dotnet/core/extensions/data-redaction).

## Check what ran

A bound Robot logs a Verbose summary at disposal or when a later initializer replaces
the binding. A sample line is `[SuperExtensions] redaction policy=orders-v1 counts=card=2, email=1`.
No matches produces `counts=none`. Use `context.Redaction.Id` and `Counts` in a host.
Counts cover detector matches and exclusions, including `name`, `type`, `pair` and
`allow-list`. They count decisions, so two observed states can count the same value
twice. The shared out-of-run default keeps no totals. A process killed before disposal
can lose the summary.

| Detector ID | Recognition |
| --- | --- |
| `card` | 12–19 decimal digits with a valid Luhn checksum. Spaces and hyphens can repeat between groups. The canonical all-zero GUID is excluded. The digits of a random GUID can pass this check, so fields for the ID of a job, a workflow, an organization or an Orchestrator record keep a canonical GUID. |
| `iban` | Two letters, two check digits and an alphanumeric body, 15–34 characters ignoring spaces, with a valid MOD 97 remainder. No national registry lookup. |
| `email` | Common address forms with a dotted domain. |
| `jwt`, `pem` | Common compact JWTs and delimited PEM blocks. |
| `cloud-key`, `github`, `sas` | AWS and Google prefixes, values after `AccountKey=`, `SharedAccessKey=` or `aws_secret_access_key=`, signed Azure keys, GitHub token prefixes and Azure signature parameters. |
| `token` | Tokens of [other providers](security-rules.md#recognized-formats), such as GitLab, Slack, Stripe, OpenAI, Anthropic, npm and UiPath. |
| `password` | The value after `Password=` or `Pwd=` with its quotes or braces, and the password in `://user:password@host`. A value without quotes or braces ends at a semicolon or the end of the line, so the mask can cover the rest of a form body. |
| `regex-1` through `regex-8` | Additional culture-invariant .NET regular expressions in configuration order. Each must consume the text to protect, with at most 512 characters per pattern. |
| `overlap` | Intersecting matches coalesce. A partial card mask cannot expose an overlapping match. |
| `secret` | A value that this workflow [read as a secret](secret-masking.md). The replacement is `[redacted:secret]`, also in the `hmac` mode. |
| `limit` | Withhold the whole input on over 1,000,000 characters, over 256 candidates, a zero-width match, a regex timeout or after one second of searches in the same value. |

Some unusual passwords can stay readable, completely or in part:

- an ODBC password without braces that starts with `=` or a quote,
- a quoted password in source code that doubles the quotes, if the password starts with a quote, a space or a
  separator such as `;`,
- a URL password with characters that a URL has to escape, for example `/` at the start.

If your data has one of these forms, add the name of the argument or property to **More sensitive names**.

Regex operations have a [50 ms timeout](https://learn.microsoft.com/en-us/dotnet/standard/base-types/best-practices-regex).
All searches in one captured value or name, such as an object or a JSON text, share one second. After that, `[redacted]`
replaces every text in it that Super has not checked, and in the `drop` mode these texts are left out.
Use patterns from a trusted source. See [table, JSON and output limits](telemetry-capture.md#limits).
Check [Studio's own controls](https://docs.uipath.com/studio/standalone/2026.10/user-guide/protecting-sensitive-information)
separately. Super only controls data passed through its own APIs.

## Build an extension

**Redact Text** and **Hash for Join** use the same detectors and the same hash in a workflow, without
Super Initialize. Both sides compile the [same source](../src/Shared/Redaction). Redact Text does not
hide a value because of its [property name](data-protection.md#clean-a-json-text) and allows more time for a long text.

The experimental `IRedactionPolicy` and `RedactionDetectors` live in
[M.Super.Extensions.Abstractions](extension-contracts.md). Use `RedactionDetectors.Default.Find(text)`
to inspect ranges. Pass names from `RedactionDetectors.Names` to the constructor to run only those
detectors. Pass a time limit as well to search documents outside a telemetry callback.
Ranges refer to the original UTF-16 input. Never log matched text.

Add a new credential format to [SecretFormats.cs](../src/Shared/Secrets/SecretFormats.cs). The
[Workflow Analyzer rules](security-rules.md) use the same list. Every exported name and value is checked against it.
Give the format a character and a short text that each match contains, so that ordinary text does not reach its pattern.
Add an example to [Synthetic.cs](../tests/Super.Governance.Activities.Tests/Synthetic.cs) and run the
[dispatch benchmark](../bench/README.md). Other recognizers, such as card numbers, belong in
[RedactionDetectors.cs](../src/Super.Extensions.Abstractions/RedactionDetectors.cs).

Use the string snapshots in `context.Arguments` directly. For a custom event, check
`context.Redaction.RedactEventName` and skip the event if it returns null. Format extra named data
with `context.Redaction.SerializeProperties` before calling [SinkPipeline](sink-delivery.md).
The pipeline checks the event name and dimensions again before queueing.
Only the producer knows whether a dimension is an explicit property, a permitted argument
or framework metadata. A direct call outside a callback must apply the run policy first.
Install only trusted extensions. They execute inside the workflow and can access
definitions or send data through other APIs.
