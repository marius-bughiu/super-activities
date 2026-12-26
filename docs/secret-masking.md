# Mask secrets that a workflow reads

A name rule finds an argument called `Password`. It does not find the same password in an address, a log text or a
JSON body. Super therefore remembers the secret values that a workflow reads and looks for them in every text that
passes its [redaction](redaction-policy.md). A match becomes `[redacted:secret]`.

| The workflow | Super sends |
| --- | --- |
| reads a password with **Get Credential** and requests `https://example.com/?key=<password>` | `https://example.com/?key=[redacted:secret]` |
| throws an exception with the text `Sign-in failed for <password>` | `Sign-in failed for [redacted:secret]` |

There is nothing to turn on. It applies to captured arguments, display names, event names and properties, exception
messages, [log messages](logs.md), the [flight recorder](flight-recorder.md), the [audit trail](audit-trail.md), all
sinks and the diagnostics of Super. In the `drop` mode of the redaction policy, Super leaves out the whole text instead.

## What counts as a secret

| Source | Values |
| --- | --- |
| A step with the [security event](security-events.md#change-what-counts-as-an-event) `credential.read`, such as **Get Credential** or **Get Username/Password** | Outputs of type SecureString, NetworkCredential or String. A String output is left out if its name contains `user` or `name`, such as `Username`. |
| A step with `secret.read`, such as **Get Secret** | All outputs of these three types |
| A step with `asset.read`, such as **Get Asset** | Outputs of type SecureString or NetworkCredential. The text of an asset is often an address or a queue name, so Super does not mask it. |
| **Get OAuth Token**, **Create JWT** and the secret of **Get Config Value** in Super | The same two types. The plain **BearerToken** or **PlainTextToken** holds the same token, so it is masked too. |
| Credentials that Super itself reads for its settings | The whole value and the parts that Super uses, such as the decoded value of each [header](opentelemetry.md#private-data) and the key after `Bearer` |

Super reads the password of a NetworkCredential and not its user name. The outputs are read when the step ends, also
if argument capture is off. They reach no extension.

To mask the text of one asset, or the output of your own activity, add an [activity rule](activity-rules.md) with the
event `secret.read`:

```json
[{"displayName":"Get the API key","securityEvent":"secret.read"}]
```

The first matching rule applies to all settings of a step. With this rule alone, the arguments of every step that no
rule matches stay out of telemetry. To mark a type of activity in the whole project, use the
[activity map](security-events.md#change-what-counts-as-an-event) `Super.Siem.ActivityMap`. It also works without the
SIEM package. One mistake makes the whole map invalid. Super then writes `SUPER-D055` and masks only the secrets of the
activities that it knows itself or that a rule marks. No rule and no map can stop
the masking for an activity that Super knows as a credential read.

## Limits

- **Only values with 8 characters or more are masked.** A shorter value, such as a PIN or `admin`, would also hide
  ordinary words and numbers. A value that has only white space or plus signs is ignored too.
- A longer value that is also an ordinary word or name disappears wherever it occurs.
- Super finds the exact value, also if escapes of JSON or of a URL in UTF-8 stand for some of its characters or a plus sign
  for a space. A value that has such escapes itself is found without them too, such as `p@ssword1` for `p%40ssword1`.
  Super does not find a part of the value, another case, Base64, XML escapes or a hash. A Basic authorization
  header is Base64, for example.
- Super can miss a value with a backslash if another backslash stands directly before it, or if a program escaped only some
  characters of the text.
- A secret can be JSON itself, such as the key file of a service account or several values of a document. Super finds the
  whole secret. It does not find one field of it or the same data with other spaces, and it can miss an object that the
  workflow has parsed from it, such as a `JObject`. A JSON text that contains such a secret becomes `[redacted:secret]` as
  a whole.
- In the `drop` mode, a diagnostic of Super can still show the rest of a text with the marker.
- Super remembers the last 256 values of a workflow. After that it forgets the one that the workflow has not read for the
  longest time and writes `SUPER-D054`.
- A text with more than 1,000,000 characters is not searched. Super withholds it as a whole, and an
  audit trail with the `hmac` mode writes no fingerprint of it.
- A step that ends before Super attaches is not seen. Put **Super Initialize** first.
- When the workflow reads another secret, Super checks again what it still holds: waiting events, spans and metrics, the
  run summary, the flight recorder and the details of a failure. A text that was shortened before could end with a part
  of the new secret, so it is withheld as a whole. What was already written to a log or a file, or handed to a
  destination, stays as it was. Security events and audit records never wait. The names of the job, such as the process, the
  machine, the folder and the Robot, are checked only when Super attaches. By default the events and spans of activities
  [wait until the end of the run](volume-control.md). In a run of more than a minute, earlier ones can leave before the
  secret is read.
- Only outputs of the three types above count. Super does not look into a dictionary, a table or another object, also not
  with `secret.read`. The session token and the signature in **Signed headers** of
  [Sign AWS Request](signing.md#sign-an-aws-request) therefore stay readable where a later step uses them.
- Super does not remember a secret that a step only receives, such as the **Secret** of
  [Verify Webhook Signature](signing.md#verify-a-webhook). It masks this value only if a step from the table above read
  it in the same workflow.
- Each workflow with its own Super Initialize has its own list. Super does not know a value that the workflow got as an
  argument. A job that [suspends](workflow-attachment.md) starts with an empty list after it resumes.
- [Coded workflows](coded-workflows.md) can read credentials without an activity. Super does not see these reads.
- Super filters only what goes through Super. The logs of UiPath and requests of the workflow itself do not change. See
  [Protecting sensitive information](https://docs.uipath.com/studio/standalone/2026.10/user-guide/protecting-sensitive-information).

Masking is a safety net. Keep secrets out of addresses, texts and exception messages.

## What stays in memory

For each value Super keeps its length, an HMAC-SHA-256 and 20 bits of a second hash, which make the search fast. It keeps
the same for up to two other forms of a value, because the search also reads escapes that belong to the value. The key
of both is random and new for each workflow, and no other workflow can compare or use the values. Nothing of this is
written to disk or sent. Super converts a SecureString to text for as long as it takes to compute the hashes. .NET can
keep this text in memory until its next garbage collection. Super keeps the credentials of its own settings as text for
the run, because it needs them.

A workflow that reads no secret and has no credential in its settings has no key and no search. With secrets, Super checks
a text once for each different length, and again for each level of escapes in it. This time counts towards the
[one second](telemetry-capture.md#limits) for the searches in one value.

## Find the place

`SUPER-D053` in the job log names the argument and the activity, never the value. Super writes it up to three times
per run:

```text
[SuperExtensions] Super masked a secret value in argument Url of activity 1.7 (UiPath.Web.Activities.HttpClient). Other logs can still contain it. [SUPER-D053]
```

It says `a text` if the value was in something other than a captured argument. The number of masked texts is in the
[redaction summary](redaction-policy.md#check-what-ran) as `secret`.
