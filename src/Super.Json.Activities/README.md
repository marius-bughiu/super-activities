![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Json.Activities

Read, change, compare and validate JSON in UiPath workflows. The activities work locally and
independently of Super Initialize.

| Task | Activity |
| --- | --- |
| Read values with JSONPath or JMESPath | **Query JSON** |
| Change one value with a JSON Pointer | **Set JSON Value**, **Remove JSON Value** |
| Apply many changes | **Merge JSON** (RFC 7396), **Patch JSON** (RFC 6902) |
| List added, removed and changed values | **Compare JSON** |
| Process a file larger than memory | **Read JSON Lines**, **Write JSON Lines** |
| Check a queue item or document | **Validate JSON Schema** |

Install it from NuGet and enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
for the Studio designer dependency. It works in Windows and cross-platform projects.

## Query, change and compare

Pass JSON text, a JToken such as the JObject from UiPath's Deserialize JSON, or a string-keyed
dictionary. Results are `Newtonsoft.Json.Linq.JToken` copies. The input never changes.

- **Query JSON** with `$.orders[?(@.status == 'Open')].id` returns the IDs of open orders. JMESPath can also
  calculate, as in `sum(orders[*].amount)`. Set the type of the result, for example `Int32`.
- **Compare JSON** ignores the values you name, such as `$..updatedAt`, and can tolerate another array order.
- **Read JSON Lines** runs its body once per batch and keeps only that batch in memory.

Dates in JSON text stay text. Comments, repeated member names, numbers above the range of a double and more
than 64 levels are errors. Keep query expressions in the workflow. Do not build them from received text.
Try the [order](https://github.com/marius-bughiu/super-activities/tree/main/samples/json-order) and
[large file](https://github.com/marius-bughiu/super-activities/tree/main/samples/json-lines) samples. The
[JSON guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/json-activities.md) explains the
query languages, limits, library licenses and the Newtonsoft.Json version.

## Check a queue item

1. Place **Validate JSON Schema** before **Add Queue Item**. Bind **Data** to your
   `Dictionary(Of String, Object)` of specific content, a `Newtonsoft.Json.Linq.JToken`
   such as a JObject or JArray, or a string containing a complete JSON document.
2. Set **Schema** to the JSON text of a trusted schema. Use the same rules as the
   destination queue. This example requires a nonempty order ID and a positive quantity.

```json
{
  "$schema": "http://json-schema.org/draft-07/schema#",
  "type": "object",
  "required": ["orderId", "quantity"],
  "properties": {
    "orderId": { "type": "string", "minLength": 1 },
    "quantity": { "type": "integer", "minimum": 1 }
  }
}
```

For `{"quantity":0}`, **Is valid** is False and **Errors** reports `/orderId`
(required) and `/quantity` (minimum). Add the item only if **Is valid** is True.
See the [dispatcher example](https://github.com/marius-bughiu/super-activities/tree/main/samples/json-dispatcher).

For exception handling, install **UiPath.System.Activities**, set **Throw on invalid**
to True and catch `UiPath.Core.BusinessRuleException` around the validation and enqueue
steps. One exception lists all violations. A missing business exception type or a bad
schema is a setup error. In report mode an invalid item returns outputs without raising
a business exception.

## Supported schemas

Use draft 4, 6, 7, 2019-09 or 2020-12. The default is draft-07 when `$schema` is absent.
Reference definitions inside the document. Validation uses no network or file resolver.
Formats are annotations. A pointer can contain field names, so keep reports private.
[Orchestrator's own queue checks](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions)
still apply when an item is submitted.

From .NET, call `Super.Json.Activities.JsonSchemaValidator.Validate(data, schema)` to
get a `JsonValidationError[]` or `JsonComparer.Compare(expected, actual)` to get a `JsonDifference[]`. Read the [engine decision and limits](https://github.com/marius-bughiu/super-activities/blob/main/docs/json-schema-engine.md).
The NuGet archive includes local reference pages under `content/docs`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Json.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
