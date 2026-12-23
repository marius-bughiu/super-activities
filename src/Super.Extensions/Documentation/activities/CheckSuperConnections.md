## Placement

Place **Check Super Connections** after **Super Initialize** to check registered
HTTP sinks. A standalone **Track Event** sender registers when first used.
A disabled, dormant or unregistered sender has no address to check.

## Check a destination

The activity issues HEAD requests using the current proxy, trust settings and
client certificate. It sends no event body or bearer token. It checks up to four
destinations concurrently. Canceling the workflow cancels outstanding checks.

Bind **Status** to a `Super.Extensions.SuperStatus` variable. For each entry in
`Status.Sinks`, inspect `Connectivity`. A null result means no check is available.

- `CheckedAt` gives the UTC time. `Stage` identifies DNS, proxy, TLS or HTTP.
- `StatusCode` holds the HTTP status when available. A 407 indicates a proxy
  authentication problem. A 405 can mean the destination rejects HEAD.
- `Reachable` means the endpoint answered. Confirm successful ingestion separately.

Read the last result with [Get Super Status](GetSuperStatus.md) without sending
another request. Check again after a reload or a change of destination.

## Minimal XAML

```xml
<super:CheckSuperConnections
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions" />
```
