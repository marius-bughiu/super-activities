## Placement

Place **Get Super Status** after **Super Initialize**. Keep the initializer
first in each XAML entry point and test case to satisfy **SUPER-001**.
You can also read the status in a Catch block after an initialization failure.

## Read a snapshot

Bind **Status** to a variable of type `Super.Extensions.SuperStatus`. Check
`Status.Attach` before reading its `State` or `Path`. The attach result is
null if Super Initialize has never run. Reading status leaves tracking
unchanged and never retries a failed attachment.

- Use `Extensions` to check loaded types and `DisabledExtensions` to identify
  extensions disabled by the circuit breaker.
- Check each entry in `Sinks` for accepted, exported, failed, dropped and
  pending events. Delivery can continue in the background. Read again for
  updated counts. `Truncated` counts names and values that were too long for
  the destination and arrived shortened.
- To request a connection test, use [Check Super Connections](CheckSuperConnections.md).
  Then read each sink's `Connectivity` result. Get Super Status itself never
  sends a network request.
- Use `ConfigurationSources` and `RedactionPolicyId` to check which sources
  and policy the workflow used. Setting values stay private.
- `PolicyId`, `PolicyVersion` and `PolicySha256` name the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md)
  if one applies. `PolicyProblem` has a [fixed word](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md#reasons)
  if the policy was rejected or could not be read.

## Minimal XAML

```xml
<super:GetSuperStatus
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions" />
```
