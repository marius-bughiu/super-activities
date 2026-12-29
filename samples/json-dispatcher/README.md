# Check an order before adding it to a queue

[Dispatch.xaml](Dispatch.xaml) checks one order without contacting Orchestrator.
Its schema uses the default JSON Schema draft-07. It requires a nonempty string
`orderId` and an integer `quantity` of at least one.

1. [Set up the local build](../README.md) of `M.Super.Json.Activities`. Copy
   `Dispatch.xaml` into the project and call it with **Invoke Workflow File**.
2. Import the arguments. Pass the dictionary you plan to enqueue as
   `SpecificContent`. For an existing queue item, use `item.SpecificContent`.
   Bind `IsValid` to a Boolean and `Errors` to a
   `Super.Json.Activities.JsonValidationError()` array.
3. Try each input below. The **Write Line** step runs only for valid orders.

| Visual Basic expression for `SpecificContent` | Result |
| --- | --- |
| `New Dictionary(Of String, Object) From {{"orderId", "A17"}, {"quantity", 2}}` | `IsValid` is true, `Errors` is empty and the workflow prints `Ready to enqueue`. |
| `New Dictionary(Of String, Object) From {{"orderId", ""}, {"quantity", 0}}` | `IsValid` is false and the workflow returns errors at `/orderId` and `/quantity` without writing anything. |

For a real dispatcher, replace **Write Line** in the **Then** branch with
**Add Queue Item**. Set the destination queue and pass the same dictionary as
the item information. Keep the validation step before that branch. The caller
can inspect each error's `Pointer`, `Keyword` and `Message` to route rejected
orders for correction. The queue's own schema still applies.

To raise a single business exception instead, install a compatible
`UiPath.System.Activities` package and set **Throw on invalid** to `True`.
An invalid order stops the workflow before the queue step. Catch
`UiPath.Core.BusinessRuleException` around the invocation and read its message
for all violations. Use report mode when the caller needs the output array.
