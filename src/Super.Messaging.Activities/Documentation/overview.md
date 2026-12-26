These activities exchange messages with a broker. They work with Kafka, RabbitMQ and Azure
Service Bus. Install the package for your broker, which adds its connection scope:

- **Kafka Connection** in `M.Super.Messaging.Kafka.Activities`
- **RabbitMQ Connection** in `M.Super.Messaging.RabbitMQ.Activities`
- **Service Bus Connection** in `M.Super.Messaging.ServiceBus.Activities`

Put the activities of this package into that scope. They use the nearest connection scope
in the same workflow file.

## Receive, work, acknowledge

1. **Receive Messages** returns a batch. An empty array means that nothing arrived in time.
2. Do the work for each message.
3. Use **Acknowledge Message** after the work has succeeded.

The broker delivers a message again if the scope ends before it was acknowledged. It can also
deliver a message twice in other cases. Use `MessageId` to detect a duplicate.

Use **Dead-letter Message** for a message that can never succeed, and give a short reason. Use
**Abandon Message** to try a message again later. **Peek Messages** looks at messages without
taking them.

## Protect the content

The activities start with a name such as `Private: Receive Messages`. Keep the prefix when you
rename them. UiPath leaves the values of such activities out of its Verbose log by default. Name
your own steps that handle a message in the same way.

The activities have not been checked in Studio or on a live Robot yet. The
[messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md)
explains what each broker supports, long robot work, stop requests and error codes.
