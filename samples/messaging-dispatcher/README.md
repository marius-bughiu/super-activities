# Move broker messages to an Orchestrator queue

[Main.xaml](Main.xaml) is a Visual Basic workflow. It receives orders from a
Kafka topic, adds one queue item per message and acknowledges the message
only after the item is stored. It repeats this until no message arrives for
ten seconds. A stop request ends it after the current batch.

## Run it

1. Create a test project for Windows or cross-platform. Add
   `M.Super.Messaging.Kafka.Activities` and `UiPath.System.Activities`. Use
   the supplied file as **Main.xaml**.
2. In **Kafka Connection**, keep **Authentication** on the mechanism of your
   broker. Choose a **Group ID** that only this dispatcher uses. Kafka counts
   the finished messages per group.
3. Save the broker's user name and password as an Orchestrator Credential
   asset named `SuperKafka`. The user needs the right to read the topic and
   the group.
4. In **Receive Messages**, replace `orders` with your topic.
5. Create the queue and turn on **Enforce unique references**.
6. Start the process with **in_BootstrapServers**, such as
   `broker-1.example.org:9093,broker-2.example.org:9093`, and **in_QueueName**.

Each queue item has the message text in the field `Body` and the message ID
as its **Reference**. A Kafka message without an ID gets
`topic/partition/offset`, which is the same on every delivery.

## Duplicates

Brokers deliver a message at least once. If the job ends between **Add Queue
Item** and **Acknowledge Message**, the next job receives the same message.
With unique references, Orchestrator refuses the second item. The Try Catch
around **Add Queue Item** looks for the text `Duplicate Reference` of
[this error](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions)
and lets the workflow acknowledge the message. Every other error stops the job,
so that the message stays in the topic.

Test this once with your Orchestrator. If it reports a duplicate with another
text, every job stops at the repeated message until you change the condition.

A queue without unique references gets a second item. For work that has no
such check, use [Run Once](../../docs/run-once.md) with the message ID as part
of its key.

## Use another broker

Replace **Kafka Connection** with **RabbitMQ Connection** or **Service Bus
Connection** and add its package instead. Move the loop into its body and set
**Source** to the queue name. For Service Bus, bind **Connection string** to
the password of the asset.

With these two brokers, a message has no ID if its publisher set none.
`message.MessageId` is then Nothing, and a queue with unique references
[refuses the item](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/transactions-requests).
Every job would stop at this message. Set **Reference** to another value that
identifies the order, such as its number in the body. If there is none, use
**Dead-letter Message** with a reason such as `MissingMessageId`.

The names of some activities start with `Private:`. Keep that prefix when you
rename them. It keeps values out of the Robot's Verbose log. The
[messaging guide](../../docs/messaging.md) explains what else is protected.

The automated test runs this workflow with a simulated broker and substitutes
for UiPath's activities. Run it with your Robot, broker and queue before use.
