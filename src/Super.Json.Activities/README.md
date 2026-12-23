![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Json.Activities

**Validate JSON Schema** checks an item before the workflow sends it to Orchestrator.
Use the same schema for every item in a batch and collect all failures before submitting
the first one. This package works independently of Super Initialize.

## Check a queue item

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency. Install this package in a Windows or cross-platform project.
2. Place **Validate JSON Schema** before **Add Queue Item**. Bind **Data** to your
   `Dictionary(Of String, Object)` of specific content, a `Newtonsoft.Json.Linq.JToken`
   such as a JObject or JArray, or a string containing a complete JSON document.
3. Set **Schema** to the JSON text of a trusted schema. Use the same rules as the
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

## Supported inputs

Use draft 4, 6, 7, 2019-09 or 2020-12. The default is draft-07 when `$schema` is absent.
Reference definitions inside the document. Validation uses no network or file resolver.
Formats are annotations. A pointer can contain field names, so keep reports private.
[Orchestrator's own queue checks](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions)
still apply when an item is submitted.

From .NET, call `Super.Json.Activities.JsonSchemaValidator.Validate(data, schema)` to
get a `JsonValidationError[]`. Read the [engine decision and limits](https://github.com/marius-bughiu/super-activities/blob/main/docs/json-schema-engine.md).
The NuGet archive includes local reference pages under `content/docs`.
