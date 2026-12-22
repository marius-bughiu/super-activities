# What can leave a workflow

**Start with argument capture off.** Leave it off when activity inputs might contain credentials or personal data. An activity display name, custom event name, exception message or a value like `Message = "call me at 555-0100"` can contain sensitive text. Filtering depends on names, types and structure. It cannot infer the meaning of arbitrary text.

If capture was already enabled, [review stored events, restrict access and rotate exposed credentials](telemetry-remediation.md).

| Source | Example | Application Insights output |
| --- | --- | --- |
| Captured input | `Message = "ready"` | `Arg.Message` with value `ready` |
| Captured input | `Password = "example"` | Property omitted |
| Captured input | `Login` holding a NetworkCredential | `Arg.Login` with value `[redacted:NetworkCredential]` |
| Track Event property | `Body` holding `{"token":"example","count":2}` | `Body` with the token value replaced by `[redacted]` and the count preserved |
| Track Event property | `Name = "DB_PASSWORD"` paired with `Value` | Value withheld |
| Captured table | Two rows with Name and Amount columns | Row count, column names and types. Cell contents are omitted. |

## Where filtering takes place

The default provider reads arguments lazily if any selected extension opts in at binding.
[Buffered records](workflow-attachment.md) carry identity and state only. The provider never
reads arguments during replay. A host that creates the dispatcher chooses capture explicitly. Inputs are eligible by default. **Capture output arguments** also permits Output and In/Out values. The workflow profile requests no variables. All capture modes now use the same activity visibility.
Review nested implementation activities when upgrading from a build with narrower capture visibility.

[Workflow observers](workflow-events.md#faults) can subscribe to fault summaries without argument
capture. Messages use the run's formatting rules. They can still contain personal or confidential
text. The bundled App Insights extension does not subscribe to these fault summaries.

A nonempty list of [Activity rules](activity-rules.md) restricts delivery to explicitly listed argument names on the first matching rule. An omitted or empty list of names allows no values. Label checks still consider the original arguments, including labels omitted from the list.

An activity exposing a true **Private** flag or a display name matching a project exclusion contributes no captured values. Super reads `runtimeOptions.excludedLoggedData` from the process's `project.json`, with `Private:*` and `*password*` as fallbacks. Activity identity and state can still be emitted. **Track Event** uses a separate path for the explicit properties you give it. These are independent of automatic argument capture and its activity exclusions.

Every applicable extension on a capturing dispatcher can access the filtered arguments. Other than omitted names and masked types, they are live objects. An object may contain nested credentials. Only install extensions you trust. Extension authors should apply `context.Redaction.WriteProperties` to the complete set of values with `context.Redaction.Format` before exporting them. Formatting one property at a time loses the relationship between a label and its value.

## Rules used by App Insights

- **Names.** Matching ignores case. The built-in fragments are `password`, `pwd`, `secret`, `token`, `key`, `credential`, `authorization` and `cookie`. Add project-specific fragments and sensitive types under **Project Settings → Super Extensions**. A matching top-level property is omitted. Matching JSON fields use `[redacted]`.
- **Types.** Recognized sensitive values include SecureString, credentials, certificates, streams, delegates and byte sequences. The replacement names the type. Character arrays can become readable text. These checks also apply inside structures that Super serializes, including Newtonsoft JSON.
- **Property names.** Track Event drops names that trigger filtering or cannot be checked. JSON can pass through unchanged. For example, `{"user":"ana"}` and `[0]` both survive as property names in `WriteProperties_JudgesNamedValuesAsOneObject_AndChecksTheirNames`. Use fixed names that contain no personal data.
- **Pairs.** A sensitive `Key` or `Name` withholds the corresponding `Value`, including pairs with other fields. A label that is itself a complex object is treated conservatively. Super avoids reading getters or enumerating lists for withheld values. An activity's key can affect the decision even when it is an excluded In/Out argument.
- **Shapes.** Data tables and rows expose shape information. Exceptions include their type and message. Dates use ISO 8601. Records, anonymous types and key/value pairs use JSON. Tuples generally expose item types, with a marker for sensitive labels. Groupings use key/value pairs. Tasks, lazy values, readers and queries use type descriptions.
- **Strings.** Capture uses the string form of other values. Track Event serializes public properties of structured values. Embedded JSON is checked for sensitive names, including JSON inside labels. For example, a comment cannot be used to retain a sensitive JSON field's original text. Malformed JSON-like text containing sensitive names, Unicode escapes or filtering markers can become `[unformattable:String]`. Plain text may pass through unchanged.

## Limits

The default maximum output length is 1,024 characters. Longer values receive a truncation marker that includes the original length. Configure the limit under **Project Settings → Super Extensions**. Truncation does not protect secrets near the beginning of a value.

Super withholds JSON text longer than 1,000,000 characters or nested beyond four embedded JSON levels. A Newtonsoft JSON representation over the 4,000,000-character budget, which charges at least 32 characters per value, is withheld before building the full text. Unreadable values and cycles can produce `[unformattable:<type>]`. A label containing a filtering marker or JSON that cannot be checked can cause its paired value to be withheld.

Run [SafeCaptureTests](../tests/Super.Extensions.Tests/SafeCaptureTests.cs) for the value and exclusion rules and [SafeTelemetryTests](../tests/Super.AppInsights.Activities.Tests/SafeTelemetryTests.cs) for assertions against recorded telemetry. Review your own extension outputs and access controls before using real data.
