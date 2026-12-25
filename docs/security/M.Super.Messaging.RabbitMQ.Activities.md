# M.Super.Messaging.RabbitMQ.Activities

**RabbitMQ Connection** connects the [messaging activities](../messaging.md) to a RabbitMQ server.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The server in **Host** and **Port**. The usual port is 5671 with TLS and 5672 without. | A scope runs | User name, password, virtual host and messages |

The [network settings](../outbound-http.md) of Super do not apply. The client opens a TCP connection itself and uses no HTTP proxy.

## Data

See the [messaging package](M.Super.Messaging.Activities.md#data).

## Local files

None.

## Secrets

**Password** is a `SecureString` input. Keep it in a credential asset. Errors leave it out, and also the host and the user.

## Permissions

At the server, a user of its own with `write` on the exchange and `read` on the queues of the job. The activities create no queue and
no exchange.

## Cryptography

TLS, on by default, from the operating system. **Host** must match the certificate, and the system must trust its issuer. With
**Use TLS** off, the password and all messages travel unencrypted.

## When it fails

It fails closed. A lost connection or a message that the server cannot route raises an error. Messages that were not
acknowledged return to the queue, so a job can see them twice.
