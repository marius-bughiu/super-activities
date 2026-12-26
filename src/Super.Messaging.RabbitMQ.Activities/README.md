![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Messaging.RabbitMQ.Activities

**RabbitMQ Connection** connects a UiPath workflow to RabbitMQ. Inside it, publish messages or
receive them in small batches. The broker keeps each message until the workflow acknowledges it.
If the job fails first, the message returns to the queue.

## Receive a first batch

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency. Install this package in a Windows or cross-platform project.
   Super Initialize is not needed.
2. Read the user name and password with **Get Credential** and bind them to **RabbitMQ
   Connection**.
3. Set **Host** and, if you do not use `/`, the **Virtual host**. TLS is on by default. **Host** must
   match the certificate of the broker.
4. Put **Receive Messages** into the scope and set **Source** to the queue.
5. Loop over the messages. Do the work, then use **Acknowledge Message** as the last step.

## What to know first

- **Publish Message** waits for the broker's confirmation. It fails if no queue would receive the
  message.
- **Abandon Message** returns a message to the queue. Quorum queues drop a message after 20 failed
  deliveries by default. Give the queue its own dead-letter exchange to keep it.
- **Dead-letter Message** sends a copy with your reason to the **Dead-letter exchange** of the scope and then
  acknowledges the original. Bind a queue to that exchange first. Without one, the activity is off.
- **Peek Messages** is not available. RabbitMQ has no such operation.
- RabbitMQ takes a message back after 30 minutes by default. From version 4.3 on, only quorum queues do
  that. Receive no more messages than the job can finish in that time. A later **Acknowledge Message**
  fails with the code `406 PRECONDITION_FAILED`.
- RabbitMQ sends no answer to an acknowledgement. If the connection breaks at that moment, an acknowledged
  message can come back. Detect duplicates by `MessageId`, or by a value in the body if the publisher sets no ID.

The [messaging guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/messaging.md)
covers duplicates, stop requests, error codes and what stays out of the logs.

The package uses [RabbitMQ.Client 7.2.2](https://www.nuget.org/packages/RabbitMQ.Client/7.2.2). CI tests it with
RabbitMQ 4.4 on Linux. TLS, Studio and a live Robot have not been checked yet.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Messaging.RabbitMQ.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
