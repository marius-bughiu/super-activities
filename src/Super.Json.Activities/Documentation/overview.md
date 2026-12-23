Read, change, compare and validate JSON in a workflow. The activities work locally, send no
data and do not require Super Initialize.

| Task | Activity |
| --- | --- |
| Read values with JSONPath or JMESPath | [Query JSON](activities/QueryJson.md) |
| Change one value | [Set JSON Value](activities/SetJsonValue.md) or [Remove JSON Value](activities/RemoveJsonValue.md) |
| Apply many changes | [Merge JSON](activities/MergeJson.md) or [Patch JSON](activities/PatchJson.md) |
| List differences | [Compare JSON](activities/CompareJson.md) |
| Process a large file | [Read JSON Lines](activities/ReadJsonLines.md) and [Write JSON Lines](activities/WriteJsonLines.md) |
| Check a queue item or document | [Validate JSON Schema](activities/ValidateJsonSchema.md) |

A document is JSON text, a JToken such as a JObject or a string-keyed dictionary such as a queue
item's `SpecificContent`. Dates in JSON text stay text. Comments, repeated member names and more than
64 levels are errors. Results are copies in the types of Newtonsoft.Json.

For **Validate JSON Schema**, bind **Is valid** to a Boolean and **Errors** to a
`Super.Json.Activities.JsonValidationError[]`. Use an If to guard Add Queue Item.
For a batch, validate every item before starting the enqueue loop.
If using **Throw on invalid**, also install UiPath.System.Activities.

Execution on a Robot and the designers in Studio are unverified.
