# M.Super.Messaging.Kafka.Activities

**Kafka Connection** connects the [messaging activities](../messaging.md) to Apache Kafka or a compatible service.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The servers in **Bootstrap servers**, and the brokers that they name | The first step in the scope that needs the broker | The sign-in, messages, offsets and the consumer group |

The [network settings](../outbound-http.md) of Super do not apply. The client opens TCP connections itself and uses no HTTP
proxy. A broker tells the client the addresses of the others, so open the firewall for all brokers of the cluster.

## Data

See the [messaging package](M.Super.Messaging.Activities.md#data). **Dead-letter Message** copies the message to the dead letter
topic, adds the reason and leaves the original in its topic until Kafka deletes it. The client's own log is off.

## Local files

None. If .NET does not find the native library `librdkafka`, the package looks for `librdkafka.redist` in the NuGet folder of the
client, then in `NUGET_PACKAGES` and in the profile of the user. [Protect these folders](host-hardening.md#super-h004).

## Secrets

**Password** is a `SecureString` input for the sign-in `Plain`, `SCRAM-SHA-256` or `SCRAM-SHA-512`. **Client settings** are plain
text in the project, so do not put a secret there.

## Permissions

At the broker, only Read on the topics and the consumer group, or Write on the topics that the job uses, including the dead letter
topic.

## Cryptography

TLS, on by default, and SCRAM. Both run in OpenSSL inside the native library `librdkafka`. They do not follow the Windows FIPS
policy or the system's TLS settings. `Confluent.Kafka` 2.16.0 [contains its own OpenSSL](../kafka-client.md), so a fix for OpenSSL
needs a new version of this package. On Windows the client trusts the root certificates of the Windows account and
elsewhere the CA files of the system.

With **Use TLS** off, messages travel unencrypted, and the sign-in `Plain` sends the password readable to everyone on the way.

## When it fails

It fails closed. A refused sign-in, a certificate that is not trusted or a missing confirmation raises an error within the
**Timeout** of the scope. A publish that timed out can still have reached the topic.
