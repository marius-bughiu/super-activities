Use **Validate JSON Schema** to check JSON text, a JSON token or a queue item
dictionary before submitting it. Keep the queue schema as a reviewed workflow
resource. The activity sends no data and does not require Super Initialize.

In report mode, bind **Is valid** to a Boolean and **Errors** to a
`Super.Json.Activities.JsonValidationError[]`. Use an If to guard Add Queue Item.
For a batch, validate every item before starting the enqueue loop.
If using **Throw on invalid**, also install UiPath.System.Activities.
