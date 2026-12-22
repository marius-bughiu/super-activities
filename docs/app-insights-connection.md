# Connect a Robot to Application Insights

Open the Application Insights resource in the Azure portal and copy **Connection string**
from **Overview**. In Studio, paste it into **Project Settings → App Insights → Connection string**.
Check both Debug and Runtime. Use separate resources if test data must stay out of production.
Keep argument capture off until you have reviewed the [capture rules](telemetry-capture.md).

## What changed since 1.0.1

The field has a new label and validation. The saved key is still `Super.AppInsights.InstrumentationKey`.
Self-hosted clients can assign the full string to `AppInsightsSettings.InstrumentationKey`.
If the host supplies a `TelemetryConfiguration`, that configuration takes precedence.
The [package upgrade instructions](../README.md#how-super-finds-extensions) cover the separate
change to extension registration.

Studio and Super Initialize validate the [connection string format](https://learn.microsoft.com/en-us/azure/azure-monitor/app/connection-strings).
Super trims surrounding whitespace and one matching pair of single or double quotes. The limit
is 4,096 characters after trimming. Use unique, semicolon-separated `name=value` fields with a
hyphenated GUID for `InstrumentationKey`. A final semicolon is fine. Keep portal fields such as
`ApplicationId`. Endpoint overrides must be absolute HTTP or HTTPS base URLs without embedded
credentials, query strings or fragments. Use HTTPS in production. For a proxy with a base path,
end the path with a slash so the SDK preserves it when appending the ingestion route.

| What the Robot sees | What to do |
| --- | --- |
| Empty setting | The extension stays dormant. Set the value for the current execution mode. |
| Invalid setting | The extension stays registered and sends nothing. Check the single error at initialization. It identifies the problem without echoing the setting. |
| Bare GUID or a string without `IngestionEndpoint` and `EndpointSuffix` | The SDK uses global ingestion. Super warns once per activation. Copy the full string from Overview because a key alone cannot determine the region. |
| Explicit `IngestionEndpoint` or a valid `EndpointSuffix` | The SDK uses the configured endpoint or constructs one from the suffix. An explicit ingestion endpoint takes precedence. |

A dormant or disabled App Insights client does not request automatic argument capture.
Other extensions can still request capture independently.

## Regional and sovereign clouds

This example shows the syntax with a placeholder key. Copy your own resource's entire value.

```text
InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://southcentralus.in.applicationinsights.azure.com/
```

Allow outbound HTTPS from the Robot to the resource's ingestion host, usually TCP 443.
For a custom proxy use its configured host and port. Check the
[Azure Monitor firewall reference](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/azure-monitor-network-access#application-insights-ingestion)
for current destinations. Global endpoints are deprecated.

| Setting | Example destination |
| --- | --- |
| Regional `IngestionEndpoint` | The exact host in the string, such as `southcentralus.in.applicationinsights.azure.com` |
| `EndpointSuffix=applicationinsights.us` | `dc.applicationinsights.us` for Azure Government |
| `EndpointSuffix=applicationinsights.azure.cn` | `dc.applicationinsights.azure.cn` for Azure China |
| Legacy fallback with the current SDK | `dc.services.visualstudio.com` |

The suffix is a DNS name. Omit the scheme, port and path. If the string includes a location
with the suffix, the SDK prefixes that location to the generated host. Use the endpoints
assigned to the resource in its own cloud.

## Resources with local authentication disabled

An instrumentation key identifies the destination. It cannot authenticate the Robot to
[Microsoft Entra protected ingestion](https://learn.microsoft.com/en-us/azure/azure-monitor/app/azure-ad-authentication).
This package currently sends with an instrumentation key, so a resource requiring Entra
authentication rejects its events. A connection string alone cannot resolve that rejection.

Managed identity on an Azure host and service principal authentication on other hosts are
planned in [#103](https://github.com/marius-bughiu/super-activities/issues/103). The identity
needs the **Monitoring Metrics Publisher** role on the resource and access to the appropriate
token service for that cloud. Keep client secrets and access tokens out of connection strings,
project settings and workflow packages.

[Registration tests](../tests/Super.AppInsights.Activities.Tests/RegistrationTests.cs) send to
a local receiver using the original settings key. [Delivery tests](../tests/Super.AppInsights.Activities.Tests/DeliveryTests.cs)
check the SDK's selected destinations and capture events in memory. [Validation tests](../tests/Super.AppInsights.Activities.Tests/ConnectionTests.cs)
cover the length limit and diagnostic messages. These checks do not contact Azure.
