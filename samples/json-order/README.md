# Update an order and list what changed

[UpdateOrder.xaml](UpdateOrder.xaml) applies the changes of an API response to an order. It needs
no connection. The [JSON guide](../../docs/json-activities.md) describes each activity.

1. [Set up the local build](../README.md) of `M.Super.Json.Activities`. Copy `UpdateOrder.xaml`
   into the project and call it with **Invoke Workflow File**.
2. Import the arguments. Pass the order as `in_Order` and the changes as `in_Changes`, both as
   JSON text. Bind `out_Order` to a `Newtonsoft.Json.Linq.JToken`, `out_LargeLines` to an array of
   String and `out_Differences` to an array of `Super.Json.Activities.JsonDifference`.
3. Try this order and these changes.

```json
{
  "id": "A17", "status": "Open", "updatedAt": "2026-12-01T08:00:00Z", "internalNote": "Call first",
  "customer": { "name": "Ada", "phone": "555-0100" },
  "lines": [ { "sku": "PEN", "quantity": 12, "amount": 18 }, { "sku": "INK", "quantity": 1, "amount": 7 } ]
}
```

```json
{ "updatedAt": "2026-12-02T09:30:00Z", "customer": { "phone": null, "city": "Cluj" } }
```

| Step | Result |
| --- | --- |
| **Merge JSON** | The city is added. `null` removes the phone number. |
| **Patch JSON** | A shipping line is appended. The `test` operation stops the workflow if the status is not `Open`, before anything changes. |
| **Query JSON** with JMESPath | The lines add up to 29.9. |
| **Set JSON Value** | `/totals/net` is created with its parent. |
| **Remove JSON Value** | The internal note is gone. A missing note is not an error. |
| **Query JSON** with JSONPath | `out_LargeLines` contains `PEN`. |
| **Compare JSON** | `out_Differences` lists `/internalNote`, `/customer/phone`, `/customer/city`, `/lines/2` and `/totals`. The change of `updatedAt` is ignored. |

Every step returns a changed copy. `in_Order` stays as it was, so the last step can compare against it.
