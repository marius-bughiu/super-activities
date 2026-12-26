## Placement

Put the messaging activities into **Body**. One scope can receive, publish and settle. It leaves the
consumer group and closes the connection when Body ends, fails or is canceled.

- **Bootstrap servers** lists one or more brokers with their ports.
- **Group ID** is needed to receive. Jobs with the same ID share the messages. Each partition belongs to one
  job at a time.
- **Authentication** is **None** by default. Choose **Plain**, **ScramSha256** or **ScramSha512** to sign in with
  **Username** and **Password**. Get both from **Get Credential**.
- **Use TLS** checks the certificate and the host name. Turn it off only for a local test broker. For a private
  certificate authority, add `ssl.ca.location` with the path of its PEM file to **Client settings**.
- **Start position** applies only while the group has no stored position. **Earliest** begins with the oldest
  message. **Latest** skips what was published before the first job joined. Later jobs miss nothing. By default,
  Kafka forgets the position of a group that had no consumer for 7 days.
- **Client settings** takes other librdkafka settings by name. Keep passwords out of it. The scope refuses the
  settings that it controls, such as `group.id`, `enable.auto.commit` and `security.protocol`. For Kerberos or
  OAuth, leave **Authentication** on **None** and set `sasl.mechanism`. Neither has been tested.

## Long work

Kafka gives the partitions of a silent consumer to another one. The scope keeps in touch with the broker
while your workflow works, for up to **Maximum processing time** after a message arrived. Raise it if one batch
takes longer than 30 minutes. A stuck job then loses its messages to another job after that time. A message whose
acknowledgement failed still counts as open work.

## Failures and cancellation

The scope connects when an activity needs the broker, so a wrong address or password shows up there. The
activity raises `Super.Messaging.Activities.BrokerException`. Its `Code` helps to find the cause.

| Code | Check |
| --- | --- |
| `Local_Transport` | Address, port and firewall, and whether both sides use TLS |
| `Local_Ssl` | The certificate of the broker. On Windows also whether the broker uses TLS |
| `Local_Authentication` | User, password and **Authentication** |
| `Local_MsgTimedOut`, `Local_TimedOut` | The firewall and the state of the cluster. No answer came in time. |
| `UnknownTopicOrPart` | The name of the topic. A publish waits about 10 seconds for a new topic before it reports this. |
| `PartitionRevoked` | Another job has taken over the partition. The message is delivered again. |

A job cannot be suspended inside the scope. Move **Wait for Job and Resume** and similar activities before or
after it. In the Main workflow of an Orchestration Process, use the scope inside a **No Persist Scope**.

A killed job blocks its partitions for about 20 seconds.

## Minimal XAML

```xml
<kafka:KafkaConnection
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:kafka="clr-namespace:Super.Messaging.Kafka.Activities;assembly=Super.Messaging.Kafka.Activities"
    DisplayName="Private: Kafka Connection" BootstrapServers="broker-1.example.org:9093"
    GroupId="orders-dispatcher">
  <kafka:KafkaConnection.Body>
    <ActivityAction>
      <Sequence DisplayName="Private: Receive and work" />
    </ActivityAction>
  </kafka:KafkaConnection.Body>
</kafka:KafkaConnection>
```
