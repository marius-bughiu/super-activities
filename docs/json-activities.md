# Work with JSON

`M.Super.Json.Activities` queries, changes and compares JSON documents and processes JSON Lines
files. It works locally, without Super Initialize or a connection. [Validate JSON Schema](json-schema-engine.md)
in the same package checks a document against a schema.

| Task | Activity |
| --- | --- |
| Read values | [Query JSON](../src/Super.Json.Activities/Documentation/activities/QueryJson.md) with JSONPath or JMESPath |
| Change one value | [Set JSON Value](../src/Super.Json.Activities/Documentation/activities/SetJsonValue.md) and [Remove JSON Value](../src/Super.Json.Activities/Documentation/activities/RemoveJsonValue.md) with a JSON Pointer |
| Apply many changes | [Merge JSON](../src/Super.Json.Activities/Documentation/activities/MergeJson.md) (RFC 7396) or [Patch JSON](../src/Super.Json.Activities/Documentation/activities/PatchJson.md) (RFC 6902) |
| Find differences | [Compare JSON](../src/Super.Json.Activities/Documentation/activities/CompareJson.md) |
| Process a large file | [Read JSON Lines](../src/Super.Json.Activities/Documentation/activities/ReadJsonLines.md) and [Write JSON Lines](../src/Super.Json.Activities/Documentation/activities/WriteJsonLines.md) |

Two samples run without a connection: [update an order](../samples/json-order/README.md) and
[filter a large export](../samples/json-lines/README.md).

## Inputs and outputs

A document is JSON text, a `Newtonsoft.Json.Linq.JToken` such as the JObject from UiPath's
[Deserialize JSON](https://docs.uipath.com/activities/other/latest/developer/deserialize-json) or a
string-keyed dictionary such as a queue item's `SpecificContent`. Results are JTokens. The
activities never change their input. They return copies.

A string is always JSON text. To pass a JSON string value as a document, include its quotes. The only
exception is **Value** of Set JSON Value, where text is stored as a string unless **Value is JSON** is on.

JSON text is read more strictly than by Json.NET itself:

- Comments, single quotes, trailing commas and repeated member names are errors.
- Dates stay text. A JObject that was parsed with Json.NET's defaults already contains
  [converted dates](https://www.newtonsoft.com/json/help/html/DatesInJSON.htm). Query JSON reads them as the text
  that Json.NET writes, such as `2026-12-01T08:00:00Z`. If the original notation differs, for example
  `2026-12-01T08:00:00.000Z`, a comparison with it finds nothing. Pass the original text in this case.
- Integers have any size up to 380 digits. Other numbers become doubles, as in Json.NET. They keep 15 to 17
  significant digits. A number above the range of a double is an error, and one too close to zero becomes 0. Ask
  the sender for a string if every digit counts.
- A document can have 64 levels. The same limit applies to tokens, dictionaries and results.

Errors name a line, position, pointer or operation. They leave out the values of the document, because
activity errors reach the Robot and Orchestrator logs. Pointers can still contain names.

## Query languages

Use JSONPath to select values and JMESPath to filter, reshape, sort, count or add them up.

| Task | JSONPath | JMESPath |
| --- | --- | --- |
| All order IDs | `$.orders[*].id` | `orders[*].id` |
| Open orders | `$.orders[?(@.status == 'Open')]` | `orders[?status == 'Open']` |
| Any depth | `$..id` | Not available |
| Total | Not available | `sum(orders[*].amount)` |
| Largest order | Not available | `max_by(orders, &amount).id` |

**JSONPath** is the dialect of Json.NET's
[SelectTokens](https://www.newtonsoft.com/json/help/html/SelectToken.htm). It differs from
[RFC 9535](https://www.rfc-editor.org/rfc/rfc9535):

- A filter needs parentheses: `[?(@.a == 1)]`.
- There are no functions such as `length()` and no `!` operator.
- A negative index needs a slice: `[-1:]` instead of `[-1]`.
- `=~ /pattern/i` tests a regular expression. RFC 9535 has `match()` and `search()` instead.
- `==` never treats a number and a string as equal.
- `>` and `<` convert text to a number, and the number in the filter decides how. With `10`, only text
  with a whole number is accepted. `12.5` is an error. With `10.0`, commas are ignored, so the text
  `12,5` counts as 125. Use these operators on numbers only. JMESPath skips text in such a comparison.

Script expressions such as `[(@.length-1)]` are rejected. Json.NET has no evaluator for them.

**JMESPath** follows the [specification](https://jmespath.org/specification.html). Write text and dates in
single quotes. Backticks contain JSON, as in `` `100` ``. In Visual Basic, member names with spaces or hyphens
need `""double quotes""` in the expression. Extensions of other implementations, such as `$`, `let`,
`group_by` and arithmetic, are not available.

Some details that the specification leaves open or that often cause mistakes:

- `==`, `!=` and `contains` compare numbers by value. `100`, `100.0` and `1e2` are equal, as in Compare JSON.
- `<` and `>` also compare two texts by their characters. This works for dates in the same ISO format, for
  example `orders[?due < '2026-12-31']`. An item with a number instead of a text is skipped.
- `sum` and `avg` add fractions as decimals, so `0.1` and `0.2` make `0.3`. A sum of whole numbers is exact. If a
  whole number or a `Decimal` token has more digits than a double holds, other results keep up to 28 digits.
- `to_number` returns null for a text that is not a JSON number, such as `12,5`.
- A step behind `[*]`, `[]`, `*`, a slice or a filter applies to each item, not to the list. `orders[?open][0]` and
  `orders[?open][?urgent]` therefore find nothing. Write `orders[?open] | [0]` for the first open order and
  `orders[?open && urgent]` for both conditions.
- Three forms apply to the new list without `|`, as in the Python and JavaScript implementations:
  - `[]`. `orders[*].lines[]` returns one list with all lines.
  - A filter behind `[?...].name`. `orders[?open].customer[?country == 'DE']` returns the German customers of
    open orders. For a list in each order, use `orders[?open].lines[] | [?sku == 'A17']`.
  - Brackets directly behind new objects or lists. ``orders[*].{id: id, count: length(lines)}[?count > `1`]``
    returns the orders with several lines.
- `!a.b` negates the value of `a.b`. `orders.*.customer.name` and `orders[*].{n: customer.name}.n` return all names.
  The Python and JavaScript implementations return null for these three.

Expressions are part of the workflow. Do not build them from received text. These limits protect a
workflow from hostile documents:

| Limit | Value |
| --- | --- |
| Length of an expression | 4,096 characters |
| Nested parts of a JMESPath expression, such as parentheses, filters and arguments | 128 |
| Values that a JMESPath expression processes or creates, all steps together | 10,000,000 |
| Values in the result of a JMESPath expression | 10,000,000 |
| Characters of text that a JMESPath expression creates | 100,000,000 |
| Filters in a JSONPath expression | 64 |
| One regular expression match | 250 ms, then the activity fails |
| Matches of a JSONPath query | 1,000,000 |

There is no limit for the total time of a query. Several `..` in one expression can visit the same
values many times. JMESPath functions that only read a list, such as `sum` and `contains`, do not count its items.

## Changes

A [JSON Pointer](https://www.rfc-editor.org/rfc/rfc6901) such as `/lines/0/sku` names exactly one value. Validate JSON Schema, Compare JSON
and Patch JSON use the same notation. Write `~` in a name as `~0` and `/` as `~1`. Array positions
start at 0. `-1`, `01` and positions behind the end are errors.

Merge JSON follows [RFC 7396](https://www.rfc-editor.org/rfc/rfc7396), which replaced RFC 7386 with
the same rules. `null` removes a member, so a merge cannot store a null in an object. A merge also cannot change
part of an array. Use Patch JSON for both. A String variable without a value counts as null.

Patch JSON follows [RFC 6902](https://www.rfc-editor.org/rfc/rfc6902). If one operation fails, there
is no result. A patch can copy and move 1,000,000 values in total. Without that limit, a short patch
that copies a document into itself could fill the memory.

## Compare documents

Compare JSON lists added, removed and changed values with their pointers. Member order, white space and the
notation of a number do not matter: `100`, `100.0` and `1e2` are equal. Text is compared by its
characters. `null` differs from a missing member.

**Ignored paths** takes JSON Pointers and JSONPath, for example `{"/id", "$..updatedAt"}` in Visual
Basic. A path that matches nothing is not an error. An ignored value counts as missing in its own document,
so a filter that matches a value in one document only never hides the value in the other one.

Arrays are compared by position. One inserted item changes every later position. Turn on **Ignore array
order** if the order has no meaning. It applies to all arrays. Repeated items count. An
item without an equal partner is then reported as a whole, once as removed and once as added.

From .NET, call `JsonComparer.Compare(expected, actual, options)`. The method is public because
[test packages](https://github.com/marius-bughiu/super-activities/issues/33) use the same engine. A
package reference keeps one implementation and one `JsonDifference` type. Shared source would give each package its own
type with the same name. [Validation](json-schema-engine.md) is shared the same way.

## Large files

[JSON Lines](https://jsonlines.org/) has one JSON value per line in UTF-8. Read JSON Lines is a scope that runs its
body once per batch. A batch has at most **Batch size** records and 16 MiB of text. A single line can
have 16 MiB without its line break. The file is closed while the body runs.

A test read a file of 1 GiB with 1,075,093 records in batches of 1,000. The live memory stayed at 9 MiB and
the run took 19 seconds on an Apple silicon Mac with .NET 8. Repeat it with the following command.
The regular test run uses 48 MiB.

```sh
SUPER_JSON_LINES_MB=1024 dotnet test tests/Super.Json.Activities.Tests -c Release -f net8.0 \
  --filter FullyQualifiedName~MemoryDoesNotGrowWithTheFile
```

### Why a scope and not a collection

An activity could also return an `IEnumerable` that reads the file while **For Each** runs. We ran
UiPath's For Each from UiPath.System.Activities 23.10.6 and 26.10.2 in process with such a collection.
Both read one item at a time, but neither disposed the enumerator after an error in the body. The file would
stay open and locked until the garbage collector runs. A lazy collection can also be read twice by accident,
for example by a Count expression, and its position cannot be saved.

The scope has none of these problems. It keeps only the byte position between batches. It
prevents persistence while it runs, because the position belongs to one file on one machine. In an
Orchestration Process, use it outside Main or inside a **No Persist Scope**.

## Json.NET version

The package needs Newtonsoft.Json 13.0.3 or later. UiPath's packages declare minimum versions without an
upper bound, so NuGet selects one copy for the whole project. We restored UiPath.System.Activities and
UiPath.WebAPI.Activities from the Official feed on 2026-12-23 without this package.

| Packages | Newtonsoft.Json |
| --- | --- |
| System 23.10.6 and WebAPI 1.18.0 | 13.0.1 |
| System 24.10.11 and WebAPI 1.21.1 | 13.0.1 |
| System 25.10.5 and WebAPI 2.3.2 | 13.0.1 |
| System 26.10.2 and WebAPI 2.5.3 | 13.0.3 |

With this package, all four projects get 13.0.3. Another package can raise it further.
UiPath.Mail.Activities 2.13.11 requires 13.0.4.

All 13.0 releases have the assembly version 13.0.0.0, so a process that has already loaded one of them uses it
for everything. The tests of this package also passed with the DLLs of 13.0.1 and 13.0.4. Version 13.0.4 added
overloads such as `JToken.WriteTo(JsonWriter)`. Code that was compiled against them fails on older copies, so a
test keeps them out of this package. Whether a Robot process can load its own older copy first is unverified.
The [live checks](robot-compatibility.md#json-live-checks) cover it.

## Libraries and licenses

| Feature | Implementation | License |
| --- | --- | --- |
| JSONPath and tokens | [Newtonsoft.Json](https://www.nuget.org/packages/Newtonsoft.Json/13.0.3) 13.0.3 | MIT |
| JMESPath, merge, patch, pointers, compare and JSON Lines | This repository | MIT |
| Schema validation | [Corvus.Text.Json](json-schema-engine.md) | Apache-2.0 |

JMESPath has no library because the maintained one for .NET did not fit. We tested
[JmesPath.Net](https://www.nuget.org/packages/JmesPath.Net/1.1.0) 1.1.0. An expression with thousands of nested
parts ended the whole process with a stack overflow, which a workflow cannot catch. It compared numbers by their
.NET types and kept null values in lists where the specification removes them. It also needs a newer Json.NET than
UiPath's own packages, and its parser package declares no license identifier.

JsonPath.Net 3.x and JsonPatch.Net 5.x were not used because their binaries come with a maintenance fee, like
[JsonSchema.Net](json-schema-engine.md#dependencies-and-alternatives).

The [tests](../tests/Super.Json.Activities.Tests) run all 908 cases of the
[public JMESPath suite](../tests/Super.Json.Activities.Tests/JmesPathSuite/README.md), the examples of RFC 7396 and
the [public RFC 6902 suite](../tests/Super.Json.Activities.Tests/JsonPatchSuite/README.md) of 112 cases. Two cases
of the latter repeat a member name in one operation. The strict parser rejects such a patch, and a separate test
covers that.
