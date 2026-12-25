# Exchange messages with Kafka, RabbitMQ and Azure Service Bus

The messaging activities let a job publish messages and receive them in small batches. The
broker keeps a received message until the workflow acknowledges it. If the job fails first,
the message comes back. The activities suit a job that works through a batch and ends. They
are not a listener that runs all day.

The automated tests run in process. Nothing here has run in Studio, on a live Robot or
against a cloud service. See [what is not verified](#not-verified-yet).

## Start with a test queue

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   designer dependency. Install the package for your broker in a Windows or cross-platform
   project. It brings the shared activities with it.

   | Broker | Package | Connection scope |
   | --- | --- | --- |
   | Apache Kafka | `M.Super.Messaging.Kafka.Activities` | **Kafka Connection** |
   | RabbitMQ | `M.Super.Messaging.RabbitMQ.Activities` | **RabbitMQ Connection** |
   | Azure Service Bus | `M.Super.Messaging.ServiceBus.Activities` | **Service Bus Connection** |

2. Store the user name and password in an Orchestrator Credential asset. Read them with
   **Get Credential** and bind the password as a `SecureString`. For Service Bus, store the
   connection string as the password.
3. Add the connection scope and enter the address of a test broker. Super Initialize is not
   needed.
4. Put **Receive Messages** into the scope. Bind **Messages** to a variable of type
   `Super.Messaging.Activities.BrokerMessage[]`.
5. Add a **For Each** over the messages. Do the work, then add **Acknowledge Message** as the
   last step.
6. Run the job once without **Acknowledge Message**. The next run receives the same messages.

The [dispatcher sample](../samples/messaging-dispatcher/README.md) moves Kafka messages to an
Orchestrator queue. For the other two brokers, read [about message IDs](#expect-duplicates) first.

### One scope per broker

The plan in [#128](https://github.com/marius-bughiu/super-activities/issues/128) names a single
**Broker Connection** scope. It became the base class `BrokerConnection` and one scope per
broker. Each scope shows only the fields of its broker and checks them before it connects. A
project loads only the client library that it uses, and nothing is looked up by name.

All other activities are shared. They use the nearest connection scope around them in the
same workflow file. A scope does not reach into an invoked workflow.

## What each broker can do

| Activity | Kafka | RabbitMQ | Service Bus |
| --- | --- | --- | --- |
| **Publish Message** | Yes | Yes | Yes |
| **Receive Messages** | Yes, with **Group ID** | Yes | Yes |
| **Acknowledge Message** | Commits the offset | Acknowledges | Completes |
| **Abandon Message** | No | Returns the message to the queue | Returns the message to the queue |
| **Dead-letter Message** | Copies it to a [topic](#dead-letters) | Copies it to an [exchange](#dead-letters) | Uses the built-in queue |
| **Peek Messages** | No | No | Yes |

An activity that the broker does not support raises `System.NotSupportedException` before it
contacts the broker. The error says what to do instead. Kafka cannot return a single message,
so **Abandon Message** does not pretend to.

### What a message contains

| Property | Content | Kafka | RabbitMQ | Service Bus |
| --- | --- | --- | --- | --- |
| `Text` | Body as UTF-8 text | Yes | Yes | Yes |
| `Body` | Body as bytes. Use `Body.ToArray()`. | Yes | Yes | Yes |
| `ReadJson()` | Body as a `Newtonsoft.Json.Linq.JToken`. Raises `System.FormatException` for invalid JSON. | Yes | Yes | Yes |
| `MessageId` | Identity for duplicate checks | Header `message-id`, or `topic/partition/offset` | Message property, or empty | Message property, or empty |
| `CorrelationId` | Link to a request | Header `correlation-id` | Message property | Message property |
| `Key` | Key of the message | Record key | Routing key | Session ID or partition key |
| `ContentType` | Media type of the body | Header `content-type` | Message property | Message property |
| `Headers` | Text values by name | The last value of a repeated header | Tables and lists are left out | Application properties. Binary values are read as UTF-8 text. |
| `DeliveryCount` | Deliveries so far, or empty | Always empty | Quorum queues, after a failed delivery | Yes |
| `Redelivered` | The broker marks a repeated delivery | Always False | Yes | Yes |
| `Source` | Where it was received | Topic | Queue | Queue or subscription |

## Publish

**Body** accepts a string, a byte array or any object. An object is sent as JSON. The content
type follows from the type unless you set it. An empty **Message ID** becomes a new GUID. Set
your own ID, such as the order number, if receivers must recognize duplicates.

**Publish Message** ends when the broker has confirmed the message:

- **Kafka:** all replicas that are in sync have stored it.
- **RabbitMQ:** a queue has taken it. A message that no queue would receive fails with the
  code `NO_ROUTE`.
- **Service Bus:** the service has accepted it.

A publish that failed, timed out or was canceled can still have arrived. Repeat it with the
same **Message ID**.

If `System.Diagnostics.Activity.Current` exists and uses the W3C format, the activity adds its
`traceparent` header, and `tracestate` if there is one. Set `traceparent` in **Headers** to
forward another trace. The `tracestate` is copied as it is, so nobody should put a secret or
personal data into it. If something listens to the source `RabbitMQ.Client.Publisher`, the
RabbitMQ client replaces the header with a child of the current trace.

To send the [trace of the job](trace-context.md#pass-the-context-on), run **Inject Trace Context** on the
dictionary for **Headers** first. It belongs to `M.Super.Extensions` and works after Super Initialize. A received
`traceparent` is an ordinary header. Super does not connect the received message with that trace.

## Receive and settle

**Receive Messages** waits up to **Maximum wait** for a first message. It returns within about a
second after that, with at most **Maximum messages**. It does not wait to fill the batch. An
empty array means that nothing arrived in time.

Settle every message once and in the scope that received it. Afterwards you can still read the
message, but settling it raises `System.InvalidOperationException`. If settling fails with a
broker error, you can try again while the scope is open.

Settle a batch before you receive the next one. With Kafka and RabbitMQ, a **Receive Messages** that
fails can also return the open messages of an earlier one.

A message that is still open when the scope ends comes back:

- **RabbitMQ** and **Service Bus** return it to the queue when the scope closes.
- **Kafka** keeps one position per partition. The next consumer starts at the first open message
  and receives everything after it again, including messages you have acknowledged.

### Expect duplicates

Each of these brokers can deliver a message more than once. If the job ends between **Add
Queue Item** and **Acknowledge Message**, the next job receives the message again. Use
`MessageId` as the **Reference** of the queue item and turn on **Enforce unique references**.
Orchestrator then refuses a second item, and the
[sample](../samples/messaging-dispatcher/README.md#duplicates) acknowledges the message. For work
without such a check, put the step into [Run Once](run-once.md) with a key that contains `MessageId`.

A RabbitMQ or Service Bus message has no ID if its publisher set none. **Publish Message** always sets
one. A queue with unique references
[refuses an item without a reference](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/transactions-requests),
so use another value that identifies the work, such as the order number in the body. Move a message
that has none aside with **Dead-letter Message**.

### Dead letters

**Dead-letter Message** moves a message aside and stores your **Reason** with it.

| Broker | Destination | Where the reason is |
| --- | --- | --- |
| Kafka | **Dead-letter topic**, or the source topic name with `.dead-letter` | Header `dead-letter-reason` |
| RabbitMQ | **Dead-letter exchange**, with the original routing key | Header `dead-letter-reason` |
| Service Bus | The entity's own dead-letter queue | `DeadLetterReason`, up to 4,096 characters |

- Kafka and RabbitMQ have no field for a reason. The activity stores a copy with the headers
  `dead-letter-reason`, `dead-letter-description` and `dead-letter-source`, waits for the
  confirmation and then acknowledges the original. A failure in between leaves a duplicate.
  It never loses the message.
- Create the Kafka topic first, unless your cluster creates topics by itself.
- Bind a queue to the RabbitMQ exchange first. The binding must accept the original routing key.
  A fanout exchange accepts all of them. Without a bound queue the activity fails with `NO_ROUTE`
  and the message stays open.
- To read dead letters in Service Bus, use `orders/$DeadLetterQueue` as **Source**.

Keep personal data out of the reason and the description. They stay with the message.

## Plan for long robot work

A broker gives a message to someone else if the job takes too long. The time starts when the
batch arrives, so receive only as many messages as the job can finish.

| Broker | Limit of the broker | What Super does |
| --- | --- | --- |
| Kafka | A consumer must poll at least every 5 minutes by default (`max.poll.interval.ms`) | Polls in the background without fetching more messages |
| RabbitMQ | A message must be acknowledged within [30 minutes by default](https://www.rabbitmq.com/docs/consumers#acknowledgement-timeout). From RabbitMQ 4.3 on, this applies to quorum queues only. | Nothing. Raise the timeout on the broker or receive fewer messages. |
| Service Bus | A message is [locked for 1 minute by default and 5 at most](https://learn.microsoft.com/en-us/azure/service-bus-messaging/message-transfers-locks-settlement) | Renews the lock in the background |

For Kafka and Service Bus, **Maximum processing time** ends this help after 30 minutes. A stuck
job then loses its messages to another robot. Raise it, up to one day, if one batch takes
longer. Lock renewal compares the lock's end with the Robot's clock, so keep the clock correct.

If the broker has taken a message back, settling it fails with the code `PartitionRevoked` for Kafka,
`406 PRECONDITION_FAILED` for RabbitMQ or `MessageLockLost` for Service Bus. The work may then be done
twice.

RabbitMQ sends no answer to an acknowledgement. If the connection breaks at that moment, **Acknowledge
Message** can succeed although the message comes back. Your [duplicate check](#expect-duplicates)
covers that case too.

## Stop, cancel and persist

- The scope closes the connection when its body ends, fails or is canceled. A client that does
  not close within 5 seconds is left behind.
- If an activity was canceled or ran out of time and its client does not stop within 5 seconds, the
  connection cannot be used again. The other activities in the scope then raise a `BrokerException`. Repeat
  the work in a new scope.
- **Stop** in Orchestrator is a request. Check **Should Stop** between batches, as the sample
  does. To stop during a long wait, put the scope in one branch of a **Parallel** and a loop with
  **Should Stop** in the other. The [retry guide](../src/Super.Activities/Documentation/activities/RetryWithBackoff.md#failures-and-cancellation)
  describes this pattern.
- **Kill** ends the process without any cleanup. RabbitMQ notices the lost connection. Service
  Bus waits until the lock expires. Kafka waits 20 seconds before the group continues.
- A job cannot be suspended while a connection is open, because a connection cannot move to another
  machine. Move **Wait for Job and Resume** and similar activities before or after the scope. Otherwise
  the workflow fails validation or does not start, with an error that names both activities. The check
  covers the workflow file with the scope. It is [the one of Lock Scope](coordination-stores.md#reject-activities-that-suspend-the-job)
  and has not been tried on a Robot. In the Main of an Orchestration Process, put the scope into a
  [No Persist Scope](https://docs.uipath.com/activities/other/latest/workflow/no-persist-scope).
- Activities in parallel branches of one scope take turns, because most clients allow one call at
  a time. A waiting **Receive Messages** therefore delays an **Acknowledge Message** in another
  branch.

## Errors

| Exception | Meaning |
| --- | --- |
| `Super.Messaging.Activities.BrokerException` | The broker or its client refused. `Code` has the name of the error. |
| `System.TimeoutException` | No answer within **Timeout**, which is 30 seconds by default. Kafka usually raises a `BrokerException` just before that. |
| `System.NotSupportedException` | The broker does not have this operation |
| `System.InvalidOperationException` | No connection scope around the activity, a message that can no longer be settled, or an activity in the scope that [would suspend the job](#stop-cancel-and-persist) |
| `System.ArgumentException` and its subclasses | An input is missing or out of range |

The messages leave out payloads, user names, addresses and the client's own text. These codes
come up often:

| Broker | Code | Check |
| --- | --- | --- |
| Kafka | `Local_Transport` | Address, port and firewall. It also appears if only one side uses TLS. |
| Kafka | `Local_Resolve` | Host name in **Bootstrap servers** |
| Kafka | `Local_Ssl` | The server certificate. For a private CA, set `ssl.ca.location` in **Client settings**. On Windows it also appears if the broker does not use TLS. |
| Kafka | `Local_Authentication` | User, password and **Authentication** |
| Kafka | `Local_MsgTimedOut` or `Local_TimedOut` | Firewall and state of the cluster. No answer came in time, and the connection reported no error. |
| Kafka | `UnknownTopicOrPart` | The topic does not exist. A publish reports this after about 10 seconds, because the cluster may be about to create the topic. |
| RabbitMQ | `ACCESS_REFUSED` | User and password |
| RabbitMQ | `530 NOT_ALLOWED` | The virtual host does not exist or the user may not use it. The first activity in the scope reports this, not the scope itself. |
| RabbitMQ | `404 NOT_FOUND` | The queue or exchange does not exist |
| RabbitMQ | `406 PRECONDITION_FAILED` | The message was [open for too long](#plan-for-long-robot-work). From **Publish Message**, it means that the message is larger than the broker allows. |
| RabbitMQ | `TLS` | The certificate of the broker, **Host** and that the port uses TLS |
| Service Bus | `Unauthorized` | The policy lacks the **Send** or **Listen** right, or the key is wrong. The first activity in the scope reports this. |
| Service Bus | `MessagingEntityNotFound` | The queue, topic or subscription does not exist |

## Protect payloads and credentials

- Super's [argument capture](telemetry-capture.md#where-filtering-takes-place) skips the
  connection scope and everything inside it. That includes your own steps, their expressions and
  their fault messages. Keep the scope small if you need fault messages from other steps.
- UiPath leaves the values of an activity out of Verbose logs if its name matches `Private:*`.
  That is the [default setting](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels)
  of a project. The messaging activities start with such a name, for example
  `Private: Receive Messages`. Keep the prefix when you rename them. Use it as well for a **For
  Each** or **Assign** that handles a message.
- The protection ends when a value leaves the scope. Take care with a variable that you read
  outside of it, an invoked workflow, **Add Queue Item**, **Log Message** and **Track Event**.
- A message object shows only its type name in a log. JSON serializers skip its content.
- Passwords and connection strings are `SecureString` inputs. The client library still holds them
  as plain text in memory. Keep them out of **Client settings**.
- The connection uses TLS by default. Super's [network settings](outbound-http.md) for proxies and
  certificates do not apply here. See the [cryptography inventory](security/cryptography.md).

## Kafka

- **Group ID** names the group of consumers that share the messages. Use one ID for all jobs of
  the same dispatcher and for nothing else. A partition belongs to one consumer at a time, so
  extra jobs stay idle once every partition has one.
- The commit stops at the first open message of a partition. If you receive messages 1 to 4 and
  acknowledge 1, 2 and 4, the group continues at 3 and receives 4 again.
- When a robot joins or leaves, some partitions can move. Open messages from a partition that moved
  are delivered to its new owner. Other consumers in the group must accept the assignment strategy
  `cooperative-sticky`. To use another one, set `partition.assignment.strategy` in **Client settings**.
- The newer [group protocol of Kafka 4](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md)
  is not supported. It takes the session timeout and the assignment from the broker, and the scope sets both.
  The client refuses `group.protocol` = `consumer` for that reason.
- The first **Receive Messages** joins the group. That takes about 3 seconds with Kafka's default
  settings. It counts towards **Timeout** of the scope and not towards **Maximum wait**. After a
  killed job it can take 20 seconds more, so do not lower **Timeout** below 30 seconds.
- **Start position** only matters while the group has no stored position for a partition. `Earliest`
  begins with the oldest message. `Latest` skips what was published before the first job joined. The
  scope stores that position at once, so later jobs miss nothing. If you add a partition to the topic,
  `Latest` skips what arrived there before a job noticed it.
- Kafka [forgets the positions](https://kafka.apache.org/44/configuration/broker-configs/#brokerconfigs_offsets.retention.minutes)
  of a group that had no consumer for 7 days, unless the cluster has another setting. The next job then
  starts like the first one. Choose `Earliest` if a longer break is possible.
- If the broker disappears after the consumer has joined, **Receive Messages** can return an empty
  array. The client keeps trying in the background.
- The producer is idempotent. A broker older than 2.8 needs the `IDEMPOTENT_WRITE` right for that
  ([KIP-679](https://cwiki.apache.org/confluence/display/KAFKA/KIP-679%3A+Producer+will+enable+the+strongest+delivery+guarantee+by+default)).
  Without it, set `enable.idempotence` to `false` in **Client settings**.
- A record without a value, called a tombstone, arrives with an empty body. You cannot publish one.
- **Client settings** accepts other [librdkafka settings](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md).
  The scope refuses the ones that it controls. Client certificates, Kerberos and OAuth are possible that
  way and untested. For Kerberos or OAuth, leave **Authentication** on `None` and set `sasl.mechanism` to
  `GSSAPI` or `OAUTHBEARER`. **Use TLS** applies to them as well.

### The native library

The Kafka client uses librdkafka, a native library with its own OpenSSL. The
[decision record](kafka-client.md) explains why and what that means for security updates and FIPS.

- NuGet downloads 43 MB. The files take about 110 MB on disk. None of this is inside Super's own
  package.
- There are builds for Windows x64 and x86, Linux x64 and ARM64, and macOS. Windows on ARM has none.
  Linux needs glibc 2.28 or later, or Alpine.
- A workflow host loads activities from the package folder and may not find native files there. The restore of UiPath
  CLI 1.208.0 names none of them for a project. Super then looks in the `librdkafka.redist` package itself. UiPath's
  [Database activities](https://github.com/UiPath/Community.Activities/blob/develop/Activities/Database/UiPath.Database/DbHelpers/DbWorkarounds.cs)
  solve the same problem in the same way.
- On Linux x64, Kerberos needs `libsasl2.so.3` from the operating system. Without this file, the client
  uses a build that has no Kerberos.

## RabbitMQ

- **Destination** is the routing key. With the default exchange, that is the name of the queue. Set
  **Exchange** on the scope to use another one. RabbitMQ has no message key, so **Publish Message**
  refuses a **Key**.
- **Use TLS** is on. **Host** must match the server certificate, and the operating system must trust it.
- Messages are persistent. Use durable queues to keep them after a restart of the broker.
- The broker sends no more messages than **Maximum messages** asks for.
- Quorum queues drop a message after [20 failed deliveries](https://www.rabbitmq.com/docs/quorum-queues#poison-message-handling)
  by default. **Abandon Message** and a scope that ends with open messages both count. Give the queue its
  own dead-letter exchange, so that the broker moves such a message instead of dropping it.
- The scope does not reconnect. After a lost connection the next activity fails, and the broker
  redelivers the open messages.

## Azure Service Bus

- **Connection string** comes from a shared access policy with only the **Send** or **Listen** right.
  Sign-in with Microsoft Entra ID is not available yet. See [the client versions](#packages-and-versions).
- **Source** is a queue, or `orders/Subscriptions/robots` for a subscription of the topic `orders`.
- The scope connects when its first activity runs.
- **Use WebSockets** connects through port 443 if a firewall blocks port 5671.
- **Key** becomes the session ID of a published message. Receiving from a queue or subscription that
  requires sessions is not supported.
- Service Bus moves a message to the dead-letter queue after 10 deliveries by default. **Abandon
  Message**, an expired lock and a scope that ends with open messages all count.

## Packages and versions

The provider packages depend on `M.Super.Messaging.Activities` and on one client library. None of the
four depends on `M.Super.Extensions`.

| Package | Client library | License | Version kept back |
| --- | --- | --- | --- |
| Kafka | `Confluent.Kafka` 2.16.0 with `librdkafka.redist` 2.16.0 | Apache-2.0, and BSD-2-Clause with [bundled libraries](kafka-client.md#licenses) | No |
| RabbitMQ | `RabbitMQ.Client` 7.2.2 | Apache-2.0 or MPL-2.0 | Yes, 7.3 exists |
| Service Bus | `Azure.Messaging.ServiceBus` 7.20.1 and `Azure.Core` 1.50.0 | MIT | Yes, 7.21 exists |

The newer RabbitMQ and Service Bus clients need `System.Diagnostics.DiagnosticSource` 9 or 10. Loading it
[fails in a host that has already loaded an older copy](app-insights-exporter.md#binding-experiment).
The newer Service Bus client also raises `Azure.Core` and Microsoft's identity library (MSAL) for the
Office 365, Mail and Azure activities in the same project. Entra ID sign-in needs that newer version.
[Dependabot](../.github/dependabot.yml) offers these versions only as security updates. Review them when
the conflict is solved.

Each package lists its libraries in its own `THIRD-PARTY-NOTICES`.

## Add another broker

A provider references `M.Super.Messaging.Activities` only.

- Derive the scope from `BrokerConnection`, its designer from `BrokerConnectionViewModel` and the
  connection from `BrokerSession`. Check the inputs in `PrepareSession`. Connect in the function that it
  returns.
- Declare the `BrokerCapabilities` and override only those operations. If a broker can only publish,
  **Receive Messages** then fails before any network call. Name the alternative in `GetAlternative`.
- Complete `PublishAsync` only after the broker has stored the message. Return from `ReceiveAsync` as soon
  as there are messages.
- Throw `BrokerException` with a text that is safe to log. The scope replaces every other error, because
  a client's text can contain payloads or credentials.
- End a call soon after its token is canceled. If it is still running 5 seconds later, the scope makes no
  further calls and only closes the session.
- The scope makes one call at a time. `DisposeAsync` can run while a canceled call is still ending.

Start with the [Service Bus provider](../src/Super.Messaging.ServiceBus.Activities), which is the
smallest. The [fake broker](../tests/Super.Messaging.Activities.Tests/FakeBroker.cs) shows the contract
without a client library. [Versioning](versioning.md) explains how the contract may change.

## Tests with real brokers

| Test | Where it runs |
| --- | --- |
| Shared activities with a fake broker | Every CI leg |
| Kafka with the simulated cluster inside librdkafka | Every CI leg |
| The native Kafka library, loaded from the package folder in a process that has no list of its files | Every CI leg. Windows has a separate step for it. |
| RabbitMQ and Service Bus with replaced clients | Every CI leg |
| Kafka 4.4 and RabbitMQ 4.4 in containers | The CI job **Integration tests (Kafka and RabbitMQ)** on Linux |
| Service Bus emulator | The CI job **Integration tests (Service Bus emulator)**. It is skipped until the owner [accepts Microsoft's terms](../tools/integration/README.md#azure-service-bus-emulator). |

The [integration test guide](../tools/integration/README.md#kafka-and-rabbitmq) has the commands to run them on
your machine with Docker, and explains how to update the images.

## Not verified yet

The [live checks](robot-compatibility.md#verify-messaging-on-a-licensed-test-robot) list how to test each item.

- Loading librdkafka in Studio and on a Robot, on Windows and Linux
- The designers in Studio, and the display names that Studio gives to a new activity
- What UiPath's Verbose log shows for steps inside a private scope
- A Service Bus namespace and the emulator
- TLS and sign-in with a real Kafka cluster, and TLS with RabbitMQ
- The sample with an Orchestrator queue, and the text of the error for a repeated reference
- The Service Bus package in one project with the Office 365 and Mail activities
