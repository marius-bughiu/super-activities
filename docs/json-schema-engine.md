# JSON Schema validation in Super

**Accepted for [#31](https://github.com/marius-bughiu/super-activities/issues/31).**
Use the runtime evaluator in [Corvus.Text.Json 5.8.15](https://www.nuget.org/packages/Corvus.Text.Json/5.8.15)
under Apache-2.0. This is the maintainer decision for the Super packages that validate JSON Schema.

The shared entry point is [JsonSchemaValidator.Validate](../src/Super.Json.Activities/Validation/JsonSchemaValidator.cs)
in `M.Super.Json.Activities`. It takes the input and the schema text, with no workflow
context or initialization. Use it for [structured output](https://github.com/marius-bughiu/super-activities/issues/28),
[configuration](https://github.com/marius-bughiu/super-activities/issues/30),
[events](https://github.com/marius-bughiu/super-activities/issues/63) and
[policy](https://github.com/marius-bughiu/super-activities/issues/49). For tests, take a test
reference. If a runtime cannot reference an activities package, move the isolated
[validation code](../src/Super.Json.Activities/Validation) to a common library and
preserve this public API. Keep one implementation and one set of dialect tests.

## When to validate

Check a batch before the first enqueue, check a queue without a server-side schema or
route all violations to one business handler. The [dispatcher](../samples/json-dispatcher)
shows the order of operations. The [Orchestrator API](https://docs.uipath.com/orchestrator/automation-suite/2.2610/api-guide/transactions-requests)
can still reject the submission, including a schema mismatch with error 1857. A workflow
can use a different draft, data conversion or schema revision from the server.

[Orchestrator's queue guide](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions)
uses draft-07 as a fallback. Super uses draft-07 when the root `$schema` is absent.
An explicit unknown root declaration fails so the author can correct a typo or
unsupported version. Use one dialect throughout a document. The optional trailing
`#` is accepted on each of these URIs.

| Draft | Root `$schema` |
| --- | --- |
| 4 | `http://json-schema.org/draft-04/schema#` |
| 6 | `http://json-schema.org/draft-06/schema#` |
| 7 | `http://json-schema.org/draft-07/schema#` |
| 2019-09 | `https://json-schema.org/draft/2019-09/schema` |
| 2020-12 | `https://json-schema.org/draft/2020-12/schema` |

## Execution and diagnostics

- Supply a trusted, reviewed schema. The [runtime evaluator](https://github.com/corvus-dotnet/Corvus.JsonSchema/blob/5.8.15/docs/RuntimeEvaluator.md)
  uses the corresponding built-in meta-schema to check its structure. A malformed
  schema or unresolved reference is a setup error. Unknown keywords can be ignored
  by the dialect. Keep application references in the document. Built-in meta-schemas
  are available offline. No HTTP or file resolver is installed.
- Each call compiles and disposes its own schema. Only the five meta-schema
  evaluators can be shared. Parallel calls can reuse `$id` with different definitions.
  Runtime code generation and regex compilation are disabled. The match timeout
  is 250 ms, the parser and evaluation depth limits are 64, and `format` and
  content keywords are annotations. These are individual limits. Bound the item
  size and schema complexity at the application boundary.
- Strings are JSON text. A parsed token or dictionary has already undergone its
  host's conversions. Use the original text to detect duplicate names or preserve
  JSON values before date or number conversion. Unreadable data yields a root
  `json` error. A valid document yields an empty array.
- For invalid documents, use `Pointer`, `Keyword` and `Message`. Paths follow
  [RFC 6901](https://www.rfc-editor.org/rfc/rfc6901#section-3).
  The root is the empty string. A missing property is reported at its intended
  location. A failure testing names with `propertyNames` points to the enclosing
  object. Multiple rules can fail at one location. Compositions such as `anyOf`
  can report the failed assertion as a whole. A failed alternative of a successful
  choice is not a violation. Results are ordered by pointer and keyword.
- The report includes field names, expected types and bounds. It omits input
  values, patterns and enumerated choices. Keep it out of public logs.
  [Validate JSON Schema](../src/Super.Json.Activities/ValidateJsonSchema.cs) can
  raise one `UiPath.Core.BusinessRuleException` from the workflow's own
  `UiPath.System.Activities` assembly. This lets
  [REFramework](https://github.com/UiPath/ReFrameWork/blob/master/Framework/SetTransactionStatus.xaml)
  apply its business exception branch without retrying the bad item. A dispatcher
  outside that framework needs its own handler. If the exception contract cannot
  be loaded, the activity reports a setup failure.

## Dependencies and alternatives

Only the Super assembly is inside the package. [Central versions](../Directory.Packages.props)
pin Corvus exactly because its detailed result format is part of the adapter.
Corvus.Regex.Ecma262 1.0.15 and NodaTime 3.3.1 also declare Apache-2.0.
System.Text.Json 10.0.16 and the Microsoft compatibility libraries use MIT.
The designer uses the existing UiPath ViewModels dependency. See the [complete
runtime notices](../src/Super.Json.Activities/THIRD-PARTY-NOTICES).
Newtonsoft.Json is MIT. Its 13.0.3 minimum lets the project resolve one compatible
13.x copy. The package uses its public JToken API at the boundary. It neither
bundles Json.NET nor loads a private copy.

| Option evaluated | Reason for the choice |
| --- | --- |
| Corvus.Text.Json | Provides detailed instance pointers, individual missing properties, local resolution and explicit dialects. The direct evaluator avoids a shared per-URI cache and a Roslyn compilation dependency. |
| [JsonSchema.Net](https://docs.json-everything.net/rn-json-schema/) | The [9.x binary terms](https://www.nuget.org/packages/JsonSchema.Net/9.7.3/License) include a maintenance fee. In a comparison with MIT 8.0.5, the hierarchical output grouped missing properties and included a failed branch under a successful choice. Building a private fork would also require maintaining and distributing it. |
| [NJsonSchema 11.6.2](https://github.com/RicoSuter/NJsonSchema/blob/v11.6.2/src/NJsonSchema/Validation/JsonSchemaValidator.cs) | MIT. Its path representation needs special handling to distinguish literal dots and brackets from nesting. Its [reference resolver](https://github.com/RicoSuter/NJsonSchema/blob/v11.6.2/src/NJsonSchema/JsonReferenceResolver.cs) also supports external files and URLs. |
| [Newtonsoft.Json.Schema](https://www.nuget.org/packages/Newtonsoft.Json.Schema/4.0.2/License) | The AGPL or commercial licensing choices do not meet the package requirements. |

## Verification for changes

Run the [validation and workflow tests](../tests/Super.Json.Activities.Tests) on .NET
8 and 10. Recheck escaped names, conditionals, false schemas, recursion, metadata,
host binding and the [UiPath CLI projects](robot-compatibility.md). Inspect the
archive and its dependency graph with the [release checks](../tools/release-checks/notices.py).
Review the engine decision again before changing its version or shipping another evaluator.

To exercise the exact business exception in a local UiPath installation, point
`SUPER_JSON_UIPATH` at the absolute path of its compatible runtime DLL and rebuild the
test project. The opt-in test supplies a real `QueueItem.SpecificContent` dictionary,
catches the installed type and verifies that the enqueue marker was never reached.

```sh
SUPER_JSON_UIPATH=/path/to/UiPath.System.Activities.dll \
  dotnet test tests/Super.Json.Activities.Tests -c Release --filter FullyQualifiedName~RealUiPathTests
```

The regular test run uses isolated assembly contexts with compatible, missing and
incompatible contracts. Neither path submits data to a queue.
