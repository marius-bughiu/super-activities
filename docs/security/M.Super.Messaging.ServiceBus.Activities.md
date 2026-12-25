# M.Super.Messaging.ServiceBus.Activities

**Service Bus Connection** connects the [messaging activities](../messaging.md) to Azure Service Bus.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The `Endpoint` of the connection string, such as `<name>.servicebus.windows.net`. Port 5671, or 443 with **Use WebSockets**. | A step in the scope needs the broker | A signed token and messages |

The [network settings](../outbound-http.md) of Super do not apply. This page was checked against `Azure.Messaging.ServiceBus` 7.20.1 and
`Azure.Core` 1.50.0. The library makes the connections. Nobody has recorded its traffic yet, and the package was not tried
with a live namespace.

## Data

See the [messaging package](M.Super.Messaging.Activities.md#data).

## Local files

None.

## Secrets

**Connection string** is a `SecureString` input and contains the access key. Keep it in a credential asset. The library signs a token
with the key and does not send the key. Errors leave out the connection string.

## Permissions

A shared access policy on one queue or topic with only **Send** or only **Listen**. **Manage** is not needed.

## Cryptography

None in Super's code. The library uses TLS of the operating system and HMAC-SHA-256 for its tokens.
See [outside the table](cryptography.md#outside-the-table).

## When it fails

It fails closed. A refused sign-in, a missing queue or an expired lock raises an error. A message whose lock expires returns to the
queue, so a job can see it twice. Service Bus moves it to the dead letter queue after the number of deliveries that you set there.
