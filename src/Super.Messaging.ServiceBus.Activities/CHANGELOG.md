# M.Super.Messaging.ServiceBus.Activities

## Unreleased

- Add **Service Bus Connection** with a shared access connection string and optional WebSockets. It uses
  Azure.Messaging.ServiceBus 7.20.1.
- Receive from queues, subscriptions and their dead-letter queues, and renew the locks during long work.
- Read binary application properties as UTF-8 text.
- Store the reason and description of a dead letter in the message.
- Return open messages to the queue when the scope ends.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.ServiceBus.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
