![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Messaging.Activities

Shared activities for message brokers. **Publish Message** sends a message and waits
until the broker has confirmed it. **Receive Messages** returns a small batch, and the
broker keeps each message until the workflow uses **Acknowledge Message**. **Abandon
Message**, **Dead-letter Message** and **Peek Messages** complete the set.

You do not need to install this package yourself. It comes with the package for your broker:

- [M.Super.Messaging.Kafka.Activities](https://github.com/marius-bughiu/super-activities/tree/main/src/Super.Messaging.Kafka.Activities)
- [M.Super.Messaging.RabbitMQ.Activities](https://github.com/marius-bughiu/super-activities/tree/main/src/Super.Messaging.RabbitMQ.Activities)
- [M.Super.Messaging.ServiceBus.Activities](https://github.com/marius-bughiu/super-activities/tree/main/src/Super.Messaging.ServiceBus.Activities)
  for Azure Service Bus

## Use it

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency. Install the package for your broker in a Windows or
   cross-platform project.
2. Add its connection scope and put the activities into the scope. They find the
   connection on their own. Super Initialize is not needed.
3. Acknowledge each message after its work is done. A message that is still open when the
   scope ends is delivered again.

A broker can deliver a message more than once. Use `MessageId` to detect that, for example
as the **Reference** of a queue item.

Not every broker supports every activity. An activity that is not available stops with a
clear error before it contacts the broker. The
[messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md)
has the full table. It also covers long robot work, stop requests, error codes and what
stays out of the logs.

## Write a provider

Reference this package, derive from `BrokerConnection` and `BrokerSession` and declare the
operations that your broker supports. The guide
[lists the rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md#add-another-broker).

The automated tests use a simulated broker. The activities have not been checked in Studio
or on a live Robot yet.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
