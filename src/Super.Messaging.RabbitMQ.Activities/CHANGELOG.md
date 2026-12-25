# M.Super.Messaging.RabbitMQ.Activities

## Unreleased

- Add **RabbitMQ Connection** with virtual host, TLS and sign-in by user name and password. It uses
  RabbitMQ.Client 7.2.2.
- Publish persistent messages to an exchange and routing key. Wait for the confirmation, and fail if no queue
  receives the message.
- Receive no more messages than requested. Acknowledge them or return them to the queue.
- Copy dead letters to an exchange with the reason, and acknowledge the original after the copy is confirmed.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.RabbitMQ.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
